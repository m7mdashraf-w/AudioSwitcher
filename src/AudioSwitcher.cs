// AudioSwitcher - switch the Windows default output device with a global hotkey,
// with a per-device volume memory and a small interactive overlay that never
// takes focus.
//
// MIT licensed. See README.md.
//
// One file on purpose: everything this program does is here, in plain C#.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AudioSwitcher
{
    // =====================================================================
    //  CONFIG - the only part most people need to change.
    //  These are the defaults; AudioSwitcher.ini next to the exe overrides
    //  them, and is written on first run.
    // =====================================================================
    internal static class Config
    {
        public static string Hotkey = "Ctrl+Alt+F10";

        // Second hotkey for the input (microphone) side. Set it to an empty
        // string to turn input switching off.
        public static string HotkeyInput = "Ctrl+Alt+F9";

        // Optional include filter: only these devices take part in the cycle.
        // Empty (the default) means every active output device, so a new machine
        // needs no configuration at all.
        public static List<string> Devices = new List<string>();

        // Optional exclude filter: devices to leave out, for example a controller
        // that shows up as a speaker. Empty by default.
        public static List<string> Exclude = new List<string>();

        // The same two filters for input (microphone) devices.
        public static List<string> DevicesInput = new List<string>();
        public static List<string> ExcludeInput = new List<string>();

        // How long the overlay stays up, in milliseconds.
        public static int HoldMs = 1400;

        // Show the overlay at all.
        public static bool ShowOverlay = true;

        public static string ConfigPath
        {
            get { return Path.Combine(AppFolder, "AudioSwitcher.ini"); }
        }

        public static string StatePath
        {
            get { return Path.Combine(AppFolder, "state.ini"); }
        }

        public static string AppFolder
        {
            get { return Path.GetDirectoryName(Application.ExecutablePath); }
        }

        public static void Load()
        {
            if (!File.Exists(ConfigPath))
            {
                Save();
                return;
            }

            foreach (string raw in File.ReadAllLines(ConfigPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string value = line.Substring(eq + 1).Trim();

                switch (key)
                {
                    case "hotkey": Hotkey = value; break;
                    case "holdms": int h; if (int.TryParse(value, out h) && h > 0) HoldMs = h; break;
                    case "showoverlay": ShowOverlay = !(value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase)); break;
                    case "devices":
                        Devices = SplitList(value);
                        break;
                    case "exclude":
                        Exclude = SplitList(value);
                        break;
                    case "hotkeyinput":
                        HotkeyInput = value;
                        break;
                    case "devicesinput":
                        DevicesInput = SplitList(value);
                        break;
                    case "excludeinput":
                        ExcludeInput = SplitList(value);
                        break;
                }
            }
        }

        private static List<string> SplitList(string value)
        {
            var list = new List<string>();
            foreach (string part in value.Split(','))
            {
                string name = part.Trim();
                if (name.Length > 0) list.Add(name);
            }
            return list;
        }

        public static void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("; AudioSwitcher configuration");
            sb.AppendLine("; Hotkey: Ctrl/Alt/Shift/Win plus a letter, digit or F1-F24.");
            sb.AppendLine("; Devices: optional. Only these output devices take part in the cycle.");
            sb.AppendLine(";          Leave empty (recommended) and every active output device is used,");
            sb.AppendLine(";          ordered by name. Nothing needs configuring on a new machine.");
            sb.AppendLine("; Exclude: optional. Output devices to leave out, comma separated.");
            sb.AppendLine("; HotkeyInput: the same, for the input (microphone) side.");
            sb.AppendLine(";              Leave empty to turn input switching off.");
            sb.AppendLine("; DevicesInput / ExcludeInput: the same filters, for input devices.");
            sb.AppendLine("Hotkey=" + Hotkey);
            sb.AppendLine("HotkeyInput=" + HotkeyInput);
            sb.AppendLine("Devices=" + string.Join(", ", Devices.ToArray()));
            sb.AppendLine("Exclude=" + string.Join(", ", Exclude.ToArray()));
            sb.AppendLine("DevicesInput=" + string.Join(", ", DevicesInput.ToArray()));
            sb.AppendLine("ExcludeInput=" + string.Join(", ", ExcludeInput.ToArray()));
            sb.AppendLine("HoldMs=" + HoldMs.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ShowOverlay=" + (ShowOverlay ? "1" : "0"));
            File.WriteAllText(ConfigPath, sb.ToString());
        }
    }

    // =====================================================================
    //  STATE - the remembered volume level of each device, by device name.
    //  Plain text, one "level<TAB>name" per line, so it can be read and
    //  fixed by hand.
    // =====================================================================
    internal static class State
    {
        private static readonly Dictionary<string, int> levels =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public static void Load()
        {
            levels.Clear();
            if (!File.Exists(Config.StatePath)) return;

            foreach (string raw in File.ReadAllLines(Config.StatePath))
            {
                string[] parts = raw.Split('\t');
                if (parts.Length < 2) continue;
                int level;
                if (!int.TryParse(parts[0], out level)) continue;
                string id = parts[1];
                if (id.Length == 0) continue;
                levels[id] = Math.Max(0, Math.Min(100, level));
                if (parts.Length >= 3 && parts[2].Length > 0) names[id] = parts[2];
            }
        }

        public static void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("; AudioSwitcher per-device volume memory: level<TAB>endpoint id<TAB>device name");
            foreach (KeyValuePair<string, int> pair in levels)
            {
                string name;
                names.TryGetValue(pair.Key, out name);
                sb.AppendLine(pair.Value.ToString(CultureInfo.InvariantCulture) + "\t" + pair.Key + "\t" + (name ?? ""));
            }
            File.WriteAllText(Config.StatePath, sb.ToString());
        }

        // Keyed by the endpoint id, which stays the same across renames and
        // re-plugs, so a level is not lost when a device is renamed.
        public static bool TryGet(string deviceId, out int level)
        {
            return levels.TryGetValue(deviceId, out level);
        }

        public static void Set(string deviceId, int level)
        {
            levels[deviceId] = Math.Max(0, Math.Min(100, level));
            if (names.ContainsKey(deviceId)) return;
        }

        private static readonly Dictionary<string, string> names =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static void Set(string deviceId, string name, int level)
        {
            Set(deviceId, level);
            if (!string.IsNullOrEmpty(name)) names[deviceId] = name;
        }
    }

    // =====================================================================
    //  CORE AUDIO - the small part of the Windows audio API this needs:
    //  list the output devices, read and write the default device, read and
    //  write a device's volume. All documented interfaces except the two
    //  marked below, which is noted in the README.
    // =====================================================================
    internal enum EDataFlow { Render = 0, Capture = 1, All = 2 }
    internal enum ERole { Console = 0, Multimedia = 1, Communications = 2 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out IMMDeviceCollection devices);
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice device);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        int RegisterEndpointNotificationCallback(IntPtr client);
        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        int GetCount(out int count);
        int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                     [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        int OpenPropertyStore(int access, out IPropertyStore store);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        int GetCount(out int count);
        int GetAt(int index, out PROPERTYKEY key);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        int Commit();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY
    {
        public Guid formatId;
        public int propertyId;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)] public short valueType;
        [FieldOffset(8)] public IntPtr pointerValue;
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr notify);
        int UnregisterControlChangeNotify(IntPtr notify);
        int GetChannelCount(out int count);
        int SetMasterVolumeLevel(float level, Guid context);
        int SetMasterVolumeLevelScalar(float level, Guid context);
        int GetMasterVolumeLevel(out float level);
        int GetMasterVolumeLevelScalar(out float level);
        int SetChannelVolumeLevel(uint channel, float level, Guid context);
        int SetChannelVolumeLevelScalar(uint channel, float level, Guid context);
        int GetChannelVolumeLevel(uint channel, out float level);
        int GetChannelVolumeLevelScalar(uint channel, out float level);
        int SetMute(bool mute, Guid context);
        int GetMute(out bool mute);
        int GetVolumeStepInfo(out uint step, out uint stepCount);
        int VolumeStepUp(Guid context);
        int VolumeStepDown(Guid context);
        int QueryHardwareSupport(out uint mask);
        int GetVolumeRange(out float min, out float max, out float increment);
    }

    // Undocumented but stable since Windows 7: the only supported way to change
    // the default endpoint. Same interface every audio switcher on Windows uses.
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    internal class PolicyConfigClient { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, out IntPtr format);
        int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, bool isDefault, out IntPtr format);
        int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName);
        int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr endpointFormat, IntPtr mixFormat);
        int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceName, bool isDefault, out long defaultPeriod, out long minimumPeriod);
        int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceName, ref long period);
        int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceName, out IntPtr mode);
        int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr mode);
        int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceName, ref PROPERTYKEY key, out PROPVARIANT value);
        int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceName, ref PROPERTYKEY key, ref PROPVARIANT value);
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceName, ERole role);
        int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceName, bool visible);
    }

    internal sealed class AudioDevice
    {
        public string Id;
        public string Name;      // "Headphone (Realtek(R) Audio)", the full Windows name

        // Windows reports the endpoint as "Device (Adapter)". The short form is
        // what people actually recognise, and what the panel shows.
        public string ShortName
        {
            get
            {
                int bracket = Name.IndexOf(" (", StringComparison.Ordinal);
                return bracket > 0 ? Name.Substring(0, bracket) : Name;
            }
        }

        // A config entry matches either the full name or the short one.
        public bool Matches(string wanted)
        {
            if (string.IsNullOrEmpty(wanted)) return false;
            return Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || ShortName.Equals(wanted, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static class Audio
    {
        private static readonly PROPERTYKEY FriendlyNameKey = new PROPERTYKEY
        {
            formatId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            propertyId = 14
        };

        private static IMMDeviceEnumerator Enumerator()
        {
            return (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        }

        public static List<AudioDevice> RenderDevices()
        {
            return Devices(EDataFlow.Render);
        }

        public static List<AudioDevice> CaptureDevices()
        {
            return Devices(EDataFlow.Capture);
        }

        public static List<AudioDevice> Devices(EDataFlow flow)
        {
            var list = new List<AudioDevice>();
            IMMDeviceCollection collection;
            if (Enumerator().EnumAudioEndpoints(flow, 1 /* DEVICE_STATE_ACTIVE */, out collection) != 0)
                return list;

            int count;
            if (collection.GetCount(out count) != 0) return list;

            for (int i = 0; i < count; i++)
            {
                IMMDevice device;
                if (collection.Item(i, out device) != 0) continue;

                string id;
                if (device.GetId(out id) != 0) continue;

                string name = FriendlyName(device);
                if (string.IsNullOrEmpty(name)) name = id;

                list.Add(new AudioDevice { Id = id, Name = name });
            }
            return list;
        }

        private static string FriendlyName(IMMDevice device)
        {
            IPropertyStore store;
            if (device.OpenPropertyStore(0 /* STGM_READ */, out store) != 0) return null;

            PROPVARIANT value;
            PROPERTYKEY key = FriendlyNameKey;
            if (store.GetValue(ref key, out value) != 0) return null;

            string result = null;
            if (value.valueType == 31 /* VT_LPWSTR */ && value.pointerValue != IntPtr.Zero)
                result = Marshal.PtrToStringUni(value.pointerValue);

            PropVariantClear(ref value);
            return result;
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT value);

        public static AudioDevice DefaultDevice()
        {
            return DefaultDevice(EDataFlow.Render);
        }

        public static AudioDevice DefaultDevice(EDataFlow flow)
        {
            IMMDevice device;
            if (Enumerator().GetDefaultAudioEndpoint(flow, ERole.Multimedia, out device) != 0)
                return null;

            string id;
            if (device.GetId(out id) != 0) return null;
            return new AudioDevice { Id = id, Name = FriendlyName(device) };
        }

        public static int VolumeOf(string deviceId)
        {
            IAudioEndpointVolume volume = EndpointVolume(deviceId);
            if (volume == null) return -1;
            float level;
            if (volume.GetMasterVolumeLevelScalar(out level) != 0) return -1;
            return (int)Math.Round(level * 100);
        }

        public static bool SetVolume(string deviceId, int percent)
        {
            IAudioEndpointVolume volume = EndpointVolume(deviceId);
            if (volume == null) return false;
            float level = Math.Max(0, Math.Min(100, percent)) / 100f;
            return volume.SetMasterVolumeLevelScalar(level, Guid.Empty) == 0;
        }

        // Some capture devices expose an endpoint volume, some do not: the driver
        // decides. Returns true only when the device both reports and accepts a level.
        public static bool VolumeIsAdjustable(string deviceId)
        {
            IAudioEndpointVolume volume = EndpointVolume(deviceId);
            if (volume == null) return false;
            float level;
            if (volume.GetMasterVolumeLevelScalar(out level) != 0) return false;
            return volume.SetMasterVolumeLevelScalar(level, Guid.Empty) == 0;
        }

        private static IAudioEndpointVolume EndpointVolume(string deviceId)
        {
            IMMDevice device;
            if (Enumerator().GetDevice(deviceId, out device) != 0) return null;

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            object iface;
            if (device.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out iface) != 0)
                return null;
            return (IAudioEndpointVolume)iface;
        }

        public static bool SetDefault(string deviceId)
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            bool ok = true;
            ok &= policy.SetDefaultEndpoint(deviceId, ERole.Console) == 0;
            ok &= policy.SetDefaultEndpoint(deviceId, ERole.Multimedia) == 0;
            ok &= policy.SetDefaultEndpoint(deviceId, ERole.Communications) == 0;
            return ok;
        }
    }

    // =====================================================================
    //  OVERLAY - a borderless, topmost window that is hit-testable but never
    //  activated. WS_EX_NOACTIVATE keeps the focus where it is, so it cannot
    //  pull you out of a game; WS_EX_TOOLWINDOW keeps it out of the taskbar
    //  and out of Alt+Tab.
    // =====================================================================
    internal sealed class OverlayForm : Form
    {
        public const int PanelWidth = 420;
        public const int PanelHeight = 96;

        private const int WsExNoActivate = 0x08000000;
        private const int WsExToolWindow = 0x00000080;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int command);

        private static readonly IntPtr TopMostHandle = new IntPtr(-1);
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpShowWindow = 0x0040;

        private const int NameLeft = 70, NameRight = 400, NameTop = 8, NameBottom = 46;
        private const int BarLeft = 76, BarRight = 376, BarTop = 62, BarBottom = 88;

        private enum Phase { Idle, FadeIn, Hold, FadeOut }

        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private Phase phase = Phase.Idle;
        private int holdLeft;
        private bool dragging;
        private bool hovered;

        public string DeviceName = "";
        public string DetailText = "";
        public int Level = -1;
        public bool IsError;
        public bool IsInput;

        public event Action NameClicked;
        public event Action<int, bool> VolumeChanged;

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            ControlBox = false;
            MinimizeBox = false;
            MaximizeBox = false;
            BackColor = Color.FromArgb(20, 21, 24);
            Opacity = 0.02;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);

            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Bounds = new Rectangle(
                area.Left + (area.Width - PanelWidth) / 2,
                area.Bottom - PanelHeight - 26,
                PanelWidth, PanelHeight);

            Region = new Region(RoundedPath(PanelWidth, PanelHeight, 18));

            timer.Interval = 15;
            timer.Tick += OnTick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WsExNoActivate;
                cp.ExStyle |= WsExToolWindow;
                return cp;
            }
        }

        private static GraphicsPath RoundedPath(int width, int height, int radius)
        {
            var path = new GraphicsPath();
            path.AddArc(0, 0, radius * 2, radius * 2, 180, 90);
            path.AddArc(width - radius * 2, 0, radius * 2, radius * 2, 270, 90);
            path.AddArc(width - radius * 2, height - radius * 2, radius * 2, radius * 2, 0, 90);
            path.AddArc(0, height - radius * 2, radius * 2, radius * 2, 90, 90);
            path.CloseFigure();
            return path;
        }

        public void ShowPanel(string device, string detail, int level, int holdMs, bool error, bool isInput)
        {
            DeviceName = device;
            DetailText = detail;
            Level = level;
            IsError = error;
            IsInput = isInput;
            holdLeft = holdMs;

            Invalidate();
            Opacity = 0.02;
            if (!Visible) Show();
            ShowWindow(Handle, 4 /* SW_SHOWNOACTIVATE */);
            SetWindowPos(Handle, TopMostHandle, 0, 0, 0, 0,
                SwpNoActivate | SwpNoMove | SwpNoSize | SwpShowWindow);

            // paint once now, before any work that blocks the UI thread
            Update();
            Application.DoEvents();

            phase = Phase.FadeIn;
            timer.Start();
        }

        public void UpdateContent(string detail, int level)
        {
            DetailText = detail;
            Level = level;
            Invalidate();
            Update();
        }

        private void OnTick(object sender, EventArgs e)
        {
            Point cursor = Cursor.Position;
            hovered = Bounds.Contains(cursor);

            if (hovered || dragging)
            {
                holdLeft = 400;   // grace, refreshed while the pointer is here
                if (phase == Phase.FadeOut) phase = Phase.Hold;
            }

            switch (phase)
            {
                case Phase.FadeIn:
                    Opacity = Math.Min(0.96, Opacity + 0.075);
                    if (Opacity >= 0.96) phase = Phase.Hold;
                    break;

                case Phase.Hold:
                    if (hovered || dragging) break;
                    holdLeft -= timer.Interval;
                    if (holdLeft <= 0) phase = Phase.FadeOut;
                    break;

                case Phase.FadeOut:
                    Opacity -= 0.055;
                    if (Opacity <= 0.02)
                    {
                        timer.Stop();
                        phase = Phase.Idle;
                        Hide();          // fully gone: not visible, not clickable
                    }
                    break;
            }
        }

        private static int LevelFromX(int x)
        {
            int clamped = Math.Min(BarRight, Math.Max(BarLeft, x));
            return (int)Math.Round((clamped - BarLeft) * 100.0 / (BarRight - BarLeft));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (phase == Phase.Idle) return;

            if (e.X >= NameLeft && e.X <= NameRight && e.Y >= NameTop && e.Y <= NameBottom)
            {
                if (NameClicked != null) NameClicked();
                return;
            }

            if (e.X >= NameLeft && e.X <= BarRight + 8 && e.Y >= BarTop && e.Y <= BarBottom)
            {
                dragging = true;
                holdLeft = 60000;
                if (phase == Phase.FadeOut) phase = Phase.Hold;
                int level = LevelFromX(e.X);
                Level = level;
                Invalidate();
                Update();
                if (VolumeChanged != null) VolumeChanged(level, false);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            int level = LevelFromX(e.X);
            if (level == Level) return;
            Level = level;
            Invalidate();
            Update();               // paint this frame now, do not wait for the next tick
            if (VolumeChanged != null) VolumeChanged(level, false);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!dragging) return;
            dragging = false;
            holdLeft = 400;
            int level = LevelFromX(e.X);
            Level = level;
            if (VolumeChanged != null) VolumeChanged(level, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Color accent = IsError ? Color.FromArgb(255, 120, 110) : Color.FromArgb(88, 196, 250);
            Color accentTop = IsError ? Color.FromArgb(58, 32, 32) : Color.FromArgb(38, 40, 46);

            using (GraphicsPath path = RoundedPath(PanelWidth, PanelHeight, 18))
            using (var background = new LinearGradientBrush(
                new Rectangle(0, 0, PanelWidth, PanelHeight), accentTop, Color.FromArgb(17, 18, 21), 90))
            using (var border = new Pen(Color.FromArgb(46, 255, 255, 255), 1))
            {
                g.FillPath(background, path);
                g.DrawPath(border, path);
            }

            using (var iconBrush = new SolidBrush(accent))
            using (var iconPen = new Pen(accent, 1.8f))
            {
                iconPen.StartCap = LineCap.Round;
                iconPen.EndCap = LineCap.Round;

                if (IsInput)
                {
                    // a microphone: capsule, cradle, stem
                    g.DrawArc(iconPen, 31, 33, 14, 22, 0, 180);
                    g.DrawLine(iconPen, 31, 44, 31, 36);
                    g.DrawLine(iconPen, 45, 44, 45, 36);
                    g.DrawArc(iconPen, 26, 40, 24, 18, 0, 180);
                    g.DrawLine(iconPen, 38, 58, 38, 64);
                    g.DrawLine(iconPen, 31, 64, 45, 64);
                }
                else
                {
                    g.FillPolygon(iconBrush, new[]
                    {
                        new PointF(27, 44), new PointF(34, 44), new PointF(42, 34),
                        new PointF(42, 62), new PointF(34, 52), new PointF(27, 52)
                    });
                    g.DrawArc(iconPen, 44, 42, 12, 12, -55, 110);
                    g.DrawArc(iconPen, 44, 39, 18, 18, -50, 100);
                }
            }

            // While the bar is being dragged the number follows the pointer, not
            // the value Core Audio reports, so it never lags behind the finger.
            string detail = dragging
                ? string.Format(CultureInfo.InvariantCulture, "{0}  -  Volume {1}%",
                    IsInput ? "Default input" : "Default output", Level)
                : DetailText;

            using (var titleFont = new Font("Segoe UI Semibold", 15f))
            using (var subFont = new Font("Segoe UI", 9.5f))
            using (var titleBrush = new SolidBrush(Color.FromArgb(246, 247, 250)))
            using (var subBrush = new SolidBrush(Color.FromArgb(158, 162, 172)))
            using (var clip = new StringFormat(StringFormatFlags.NoWrap))
            {
                clip.Trimming = StringTrimming.EllipsisCharacter;
                clip.Alignment = StringAlignment.Near;
                g.DrawString(DeviceName, titleFont, titleBrush, new RectangleF(74, 17, 320, 28), clip);
                g.DrawString(detail, subFont, subBrush, new RectangleF(76, 47, 318, 20), clip);
            }

            if (Level >= 0)
            {
                using (var track = new SolidBrush(Color.FromArgb(44, 255, 255, 255)))
                    g.FillRectangle(track, BarLeft, 72, BarRight - BarLeft, 4);

                int percent = Math.Min(100, Math.Max(0, Level));
                int width = Math.Max(3, (BarRight - BarLeft) * percent / 100);
                using (var fill = new SolidBrush(accent))
                    g.FillRectangle(fill, BarLeft, 72, width, 4);
            }
        }
    }

    // =====================================================================
    //  HOTKEY - a hidden window that only exists to receive WM_HOTKEY.
    // =====================================================================
    internal sealed class HotkeyWindow : Form
    {
        private const int WmHotkey = 0x0312;
        public const int OutputId = 0xA55;
        public const int InputId = 0xA56;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, int modifiers, int virtualKey);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public event Action<int> Pressed;

        public bool Register(int modifiers, int virtualKey, int id)
        {
            // MOD_NOREPEAT: holding the key does not repeat the switch
            return RegisterHotKey(Handle, id, modifiers | 0x4000, virtualKey);
        }

        public void Unregister()
        {
            UnregisterHotKey(Handle, OutputId);
            UnregisterHotKey(Handle, InputId);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey)
            {
                int id = m.WParam.ToInt32();
                if (id == OutputId || id == InputId)
                {
                    if (Pressed != null) Pressed(id);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW
                return cp;
            }
        }
    }

    internal static class HotkeySpec
    {
        public static bool TryParse(string text, out int modifiers, out int virtualKey)
        {
            modifiers = 0;
            virtualKey = 0;
            if (string.IsNullOrEmpty(text)) return false;

            string[] parts = text.Split('+');
            if (parts.Length < 2) return false;

            for (int i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i].Trim().ToUpperInvariant())
                {
                    case "CTRL":
                    case "CONTROL": modifiers |= 0x0002; break;
                    case "ALT": modifiers |= 0x0001; break;
                    case "SHIFT": modifiers |= 0x0004; break;
                    case "WIN":
                    case "WINDOWS": modifiers |= 0x0008; break;
                    default: return false;
                }
            }

            string key = parts[parts.Length - 1].Trim().ToUpperInvariant();
            if (key.Length == 1)
            {
                virtualKey = key[0];
                return true;
            }
            if (key.Length >= 2 && key[0] == 'F')
            {
                int number;
                if (int.TryParse(key.Substring(1), out number) && number >= 1 && number <= 24)
                {
                    virtualKey = 0x70 + number - 1;
                    return true;
                }
            }
            switch (key)
            {
                case "SPACE": virtualKey = 0x20; return true;
                case "TAB": virtualKey = 0x09; return true;
                case "INSERT": virtualKey = 0x2D; return true;
                case "DELETE": virtualKey = 0x2E; return true;
                case "HOME": virtualKey = 0x24; return true;
                case "END": virtualKey = 0x23; return true;
                case "PAGEUP": virtualKey = 0x21; return true;
                case "PAGEDOWN": virtualKey = 0x22; return true;
            }
            return false;
        }
    }

    // =====================================================================
    //  APP - the switch itself.
    // =====================================================================
    internal enum Channel { Output, Input }

    internal sealed class App : ApplicationContext
    {
        private readonly OverlayForm overlay = new OverlayForm();
        private readonly HotkeyWindow hotkey = new HotkeyWindow();
        private DateTime lastSwitch = DateTime.MinValue;
        private bool queuedPressTaken;
        private string shownDeviceId = "";
        private Channel shownChannel = Channel.Output;

        public App()
        {
            Config.Load();
            State.Load();

            hotkey.FormBorderStyle = FormBorderStyle.None;
            hotkey.StartPosition = FormStartPosition.Manual;
            hotkey.Bounds = new Rectangle(-32000, -32000, 1, 1);
            hotkey.ShowInTaskbar = false;
            hotkey.Opacity = 0;
            hotkey.Show();

            hotkey.Pressed += OnHotkey;
            overlay.NameClicked += OnNameClicked;
            overlay.VolumeChanged += OnVolumeChanged;

            int modifiers, virtualKey;
            bool outputOk = HotkeySpec.TryParse(Config.Hotkey, out modifiers, out virtualKey)
                            && hotkey.Register(modifiers, virtualKey, HotkeyWindow.OutputId);
            if (!outputOk) Log("The output hotkey \"" + Config.Hotkey + "\" could not be registered.");

            bool inputOk = false;
            if (!string.IsNullOrEmpty(Config.HotkeyInput))
            {
                inputOk = HotkeySpec.TryParse(Config.HotkeyInput, out modifiers, out virtualKey)
                          && hotkey.Register(modifiers, virtualKey, HotkeyWindow.InputId);
                if (!inputOk) Log("The input hotkey \"" + Config.HotkeyInput + "\" could not be registered.");
            }

            if (!outputOk && !inputOk)
            {
                ShowFatal("Neither hotkey could be registered. Another program may already be using them. Change Hotkey= and HotkeyInput= in AudioSwitcher.ini.");
                return;
            }

            Log("Started. Output hotkey " + Config.Hotkey + ", input hotkey " + (Config.HotkeyInput == "" ? "off" : Config.HotkeyInput) + ".");
        }

        private static EDataFlow FlowOf(Channel channel)
        {
            return channel == Channel.Input ? EDataFlow.Capture : EDataFlow.Render;
        }

        private static string Detail(int level, Channel channel)
        {
            string what = channel == Channel.Input ? "Default input" : "Default output";
            if (level < 0) return what + "  -  volume not adjustable by Windows";
            return what + "  -  Volume " + level + "%";
        }

        private void OnHotkey(int id)
        {
            // A press that lands while a switch is running is dispatched right
            // after it. Allow exactly one of those, so a quick double press
            // toggles back, but a spammed key cannot build a backlog.
            DateTime now = DateTime.UtcNow;
            if ((now - lastSwitch).TotalMilliseconds < 150)
            {
                if (queuedPressTaken) return;
                queuedPressTaken = true;
            }
            else
            {
                queuedPressTaken = false;
            }
            SwitchTo(id == HotkeyWindow.InputId ? Channel.Input : Channel.Output, null);
        }

        // Enumerated fresh on every switch, never cached, so a device plugged in
        // or removed while the app is running is picked up on the next press.
        // The order is by device name, which is stable across reboots.
        private static List<AudioDevice> Cycle(Channel channel)
        {
            List<AudioDevice> all = Audio.Devices(FlowOf(channel));
            all.Sort(delegate(AudioDevice a, AudioDevice b)
            {
                int byName = string.Compare(a.ShortName, b.ShortName, StringComparison.OrdinalIgnoreCase);
                return byName != 0 ? byName : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            List<string> include = channel == Channel.Input ? Config.DevicesInput : Config.Devices;
            List<string> exclude = channel == Channel.Input ? Config.ExcludeInput : Config.Exclude;

            var result = new List<AudioDevice>();
            foreach (AudioDevice device in all)
            {
                if (include.Count > 0 && !include.Exists(delegate(string wanted) { return device.Matches(wanted); }))
                    continue;
                if (exclude.Exists(delegate(string unwanted) { return device.Matches(unwanted); }))
                    continue;
                result.Add(device);
            }
            return result;
        }

        // Two devices can share a short name (his machine has two "Headset
        // Microphone" endpoints). Show the full name when that happens, so the
        // panel never leaves you guessing which one you are on.
        private static string DisplayNameFor(AudioDevice device, List<AudioDevice> devices)
        {
            int sameShortName = 0;
            foreach (AudioDevice other in devices)
            {
                if (string.Equals(other.ShortName, device.ShortName, StringComparison.OrdinalIgnoreCase))
                    sameShortName++;
            }
            return sameShortName > 1 ? device.Name : device.ShortName;
        }

        private void SwitchTo(Channel channel, string targetName)
        {
            try
            {
                List<AudioDevice> devices = Cycle(channel);
                string label = channel == Channel.Input ? "input" : "output";

                if (devices.Count == 0)
                {
                    ShowProblem(channel, "No " + label + " devices were found.");
                    return;
                }

                // One device is not a choice: show it and leave everything alone.
                if (devices.Count == 1)
                {
                    AudioDevice only = devices[0];
                    int onlyLevel = Audio.VolumeOf(only.Id);
                    shownDeviceId = only.Id;
                    shownChannel = channel;
                    if (Config.ShowOverlay)
                        overlay.ShowPanel(DisplayNameFor(only, devices), Detail(onlyLevel, channel), onlyLevel, Config.HoldMs, false, channel == Channel.Input);
                    return;
                }

                AudioDevice current = Audio.DefaultDevice(FlowOf(channel));

                // Remember the level of the device we are leaving, if it is still here.
                if (current != null)
                {
                    int leaving = Audio.VolumeOf(current.Id);
                    if (leaving >= 0) State.Set(current.Id, current.Name, leaving);
                }

                AudioDevice next;
                if (!string.IsNullOrEmpty(targetName))
                {
                    next = devices.Find(d => d.Matches(targetName)) ?? devices[0];
                }
                else if (current == null)
                {
                    // The default device disappeared (unplugged, disabled). Fall back
                    // to the first device in the cycle rather than failing.
                    next = devices[0];
                }
                else
                {
                    int index = devices.FindIndex(d => d.Id == current.Id);
                    next = index < 0 ? devices[0] : devices[(index + 1) % devices.Count];
                }

                int remembered;
                int target;
                if (State.TryGet(next.Id, out remembered))
                {
                    target = remembered;
                }
                else
                {
                    int live = Audio.VolumeOf(next.Id);
                    target = live >= 0 ? live : 50;
                }

                // The panel goes up first, and is painted before the switch runs.
                shownDeviceId = next.Id;
                shownChannel = channel;
                if (Config.ShowOverlay)
                    overlay.ShowPanel(DisplayNameFor(next, devices), Detail(target, channel), target, Config.HoldMs, false, channel == Channel.Input);

                Audio.SetDefault(next.Id);

                // Only touch the volume when Windows actually exposes one.
                if (Audio.VolumeIsAdjustable(next.Id))
                {
                    Audio.SetVolume(next.Id, target);
                }
                else
                {
                    target = -1;
                }

                AudioDevice after = Audio.DefaultDevice(FlowOf(channel));
                if (after == null || after.Id != next.Id)
                {
                    ShowProblem(channel, "Windows did not switch to " + next.ShortName + ".");
                    return;
                }

                if (target >= 0)
                {
                    int applied = Audio.VolumeOf(next.Id);
                    if (applied >= 0) target = applied;
                    State.Set(next.Id, next.Name, target);
                    State.Save();
                }

                if (Config.ShowOverlay) overlay.UpdateContent(Detail(target, channel), target);
            }
            catch (Exception ex)
            {
                Log("Switch failed: " + ex.Message);
                ShowProblem(channel, ex.Message);
            }
            finally
            {
                lastSwitch = DateTime.UtcNow;
            }
        }

        private void OnNameClicked()
        {
            try
            {
                List<AudioDevice> devices = Cycle(shownChannel);
                if (devices.Count == 0 || devices.Count == 1) return;

                int index = devices.FindIndex(d => d.Id == shownDeviceId);
                AudioDevice target = index < 0 ? devices[0] : devices[(index + 1) % devices.Count];
                SwitchTo(shownChannel, target.ShortName);
            }
            catch (Exception ex)
            {
                Log("Click on the device name failed: " + ex.Message);
            }
        }

        private void OnVolumeChanged(int level, bool final)
        {
            try
            {
                List<AudioDevice> devices = Cycle(shownChannel);
                AudioDevice shown = devices.Find(d => d.Id == shownDeviceId);
                if (shown == null) return;

                Audio.SetVolume(shown.Id, level);

                if (final)
                {
                    State.Set(shown.Id, shown.Name, level);
                    State.Save();
                    overlay.UpdateContent(Detail(level, shownChannel), level);
                }
            }
            catch (Exception ex)
            {
                Log("Volume change failed: " + ex.Message);
            }
        }

        private void ShowProblem(Channel channel, string message)
        {
            if (!Config.ShowOverlay) return;
            overlay.ShowPanel("Audio switch failed", message, -1, 3000, true, channel == Channel.Input);
        }

        private static void ShowFatal(string message)
        {
            MessageBox.Show(message, "AudioSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public static void Log(string message)
        {
            try
            {
                File.AppendAllText(Path.Combine(Config.AppFolder, "AudioSwitcher.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message + Environment.NewLine);
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { hotkey.Unregister(); } catch { }
                hotkey.Dispose();
                overlay.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args != null && args.Length > 0 && args[0] == "--diagnose")
            {
                Diagnose();
                return;
            }

            bool created;
            using (var mutex = new Mutex(true, @"Local\AudioSwitcher", out created))
            {
                if (!created) return;    // one copy only

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var app = new App();
                Application.Run(app);
            }
        }

        // Writes what the program can see to AudioSwitcher.diagnose.txt and exits.
        // Useful when a device misbehaves: it shows every endpoint, its level, and
        // whether Windows lets this program change that level.
        private static void Diagnose()
        {
            var report = new StringBuilder();
            report.AppendLine("AudioSwitcher diagnose, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            Config.Load();
            State.Load();
            report.AppendLine("Config file: " + Config.ConfigPath);
            report.AppendLine("Hotkey=" + Config.Hotkey + "   HotkeyInput=" + Config.HotkeyInput);
            report.AppendLine();

            foreach (EDataFlow flow in new[] { EDataFlow.Render, EDataFlow.Capture })
            {
                report.AppendLine(flow == EDataFlow.Render ? "OUTPUT DEVICES" : "INPUT DEVICES");
                AudioDevice current = Audio.DefaultDevice(flow);
                foreach (AudioDevice device in Audio.Devices(flow))
                {
                    int level = Audio.VolumeOf(device.Id);
                    bool adjustable = Audio.VolumeIsAdjustable(device.Id);
                    int remembered;
                    bool hasRemembered = State.TryGet(device.Id, out remembered);

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0}{1,-40} volume={2,-5} adjustable={3,-6} remembered={4}",
                        (current != null && current.Id == device.Id) ? "* " : "  ",
                        device.ShortName,
                        level < 0 ? "n/a" : level.ToString(CultureInfo.InvariantCulture),
                        adjustable ? "yes" : "no",
                        hasRemembered ? remembered.ToString(CultureInfo.InvariantCulture) : "-"));
                    report.AppendLine("      id: " + device.Id);
                    report.AppendLine("      name: " + device.Name);
                }
                report.AppendLine();
            }

            File.WriteAllText(Path.Combine(Config.AppFolder, "AudioSwitcher.diagnose.txt"), report.ToString());
        }
    }
}
