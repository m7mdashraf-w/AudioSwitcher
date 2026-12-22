// AudioSwitcher - switch the Windows default output device with a global hotkey,
// with a per-device volume memory and a small interactive overlay that never
// takes focus.
//
// MIT licensed. See README.md.
//
// One file on purpose: everything this program does is here, in plain C#.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Media;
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

        // Windows names an endpoint "Device (Adapter)". When two endpoints share
        // the device part (Speaker and speakers, say), the adapter is the only
        // thing on screen that tells them apart, so that is what the panel shows.
        public string AdapterName
        {
            get
            {
                int open = Name.IndexOf('(');
                int close = Name.LastIndexOf(')');
                if (open < 0 || close <= open) return "";
                string inside = Name.Substring(open + 1, close - open - 1);
                inside = inside.Replace("(R)", "").Replace("(TM)", "").Replace("\u00ae", "").Replace("\u2122", "");
                // Windows numbers duplicates as "2- DualSense ...": drop that prefix.
                inside = System.Text.RegularExpressions.Regex.Replace(inside.Trim(), @"^\d+\s*-\s*", "");
                return string.Join(" ", inside.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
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

        // Wheel over the panel changes the volume. The panel never takes focus, so
        // Windows sends the wheel to whichever app is focused; a low-level mouse
        // hook sees it first and swallows the notch that the panel used, so the app
        // underneath does not scroll while the volume moves.
        private const int WhMouseLl = 14;
        private const int WmMouseWheel = 0x020A;
        private const int WheelStep = 2;

        private delegate IntPtr LowLevelMouseProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseHookPoint { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseHookData
        {
            public MouseHookPoint Point;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc procedure, IntPtr module, uint threadId);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        private enum Phase { Idle, FadeIn, Hold, FadeOut }

        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private Phase phase = Phase.Idle;
        private int holdLeft;
        private bool dragging;
        private bool hovered;
        private IntPtr mouseHook = IntPtr.Zero;
        private LowLevelMouseProc mouseHookProc;   // the OS holds a raw pointer: keep it alive
        private int wheelPersist;
        private bool wheelDirty;

        public enum GlyphKind { Speaker, Headphone, Microphone }

        public string DeviceName = "";
        public string DetailText = "";
        public int Level = -1;
        public bool IsError;
        public bool IsInput;
        private GlyphKind glyph = GlyphKind.Speaker;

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

        public void ShowPanel(string device, string detail, int level, int holdMs, bool error, bool isInput, string fullName)
        {
            DeviceName = device;
            DetailText = detail;
            Level = level;
            IsError = error;
            IsInput = isInput;
            glyph = GlyphFor(string.IsNullOrEmpty(fullName) ? device : fullName, isInput);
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

            InstallWheelHook();
            phase = Phase.FadeIn;
            timer.Start();
        }

        private void InstallWheelHook()
        {
            if (mouseHook != IntPtr.Zero) return;
            if (mouseHookProc == null) mouseHookProc = OnMouseHook;
            mouseHook = SetWindowsHookEx(WhMouseLl, mouseHookProc, GetModuleHandle(null), 0);
        }

        private void RemoveWheelHook()
        {
            if (mouseHook == IntPtr.Zero) return;
            UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
        }

        private IntPtr OnMouseHook(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && wParam == (IntPtr)WmMouseWheel && Visible && phase != Phase.Idle && !IsError)
            {
                MouseHookData data = (MouseHookData)Marshal.PtrToStructure(lParam, typeof(MouseHookData));
                if (Bounds.Contains(new Point(data.Point.X, data.Point.Y)))
                {
                    int delta = (short)((data.MouseData >> 16) & 0xFFFF);
                    if (delta != 0)
                    {
                        int notches = Math.Max(1, Math.Abs(delta) / 120);
                        int start = Level < 0 ? 0 : Level;
                        int level = start + (delta > 0 ? 1 : -1) * notches * WheelStep;
                        level = Math.Max(0, Math.Min(100, level));
                        if (level != Level)
                        {
                            Level = level;
                            holdLeft = 900;
                            if (phase == Phase.FadeOut) phase = Phase.Hold;
                            wheelDirty = true;
                            wheelPersist = 400;
                            App.Log("Wheel over the panel: " + level + "%");
                            Invalidate();
                            Update();
                            if (VolumeChanged != null) VolumeChanged(level, false);
                        }
                    }
                    return (IntPtr)1;   // the notch was ours: do not pass it on
                }
            }
            return CallNextHookEx(mouseHook, code, wParam, lParam);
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

            // A wheel turn changes the level immediately but writes the state file
            // once the turning stops, the same way the drag does on mouse up.
            if (wheelDirty)
            {
                wheelPersist -= timer.Interval;
                if (wheelPersist <= 0)
                {
                    wheelDirty = false;
                    if (VolumeChanged != null) VolumeChanged(Level, true);
                }
            }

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
                        RemoveWheelHook();
                        Hide();          // fully gone: not visible, not clickable
                    }
                    break;
            }
        }

        // The picture follows what the device is: headphones and headsets get a
        // headphone, microphones get a microphone, everything else a speaker.
        private static GlyphKind GlyphFor(string name, bool isInput)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("headphone") || n.Contains("headset") || n.Contains("earphone")
                || n.Contains("earbud") || n.Contains("airpod") || n.Contains("head-mounted"))
                return GlyphKind.Headphone;
            if (isInput) return GlyphKind.Microphone;
            return GlyphKind.Speaker;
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

                if (glyph == GlyphKind.Microphone)
                {
                    // a microphone: capsule, cradle, stem
                    g.DrawArc(iconPen, 31, 33, 14, 22, 0, 180);
                    g.DrawLine(iconPen, 31, 44, 31, 36);
                    g.DrawLine(iconPen, 45, 44, 45, 36);
                    g.DrawArc(iconPen, 26, 40, 24, 18, 0, 180);
                    g.DrawLine(iconPen, 38, 58, 38, 64);
                    g.DrawLine(iconPen, 31, 64, 45, 64);
                }
                else if (glyph == GlyphKind.Headphone)
                {
                    // a headphone: a band over the top, two ear cups
                    g.DrawArc(iconPen, 26, 29, 24, 28, 180, 180);
                    using (var cup = new SolidBrush(accent))
                    {
                        g.FillRectangle(cup, 23, 42, 8, 15);
                        g.FillRectangle(cup, 45, 42, 8, 15);
                    }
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
            string detail = (dragging || wheelDirty)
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
            {                using (var track = new SolidBrush(Color.FromArgb(44, 255, 255, 255)))
                    g.FillRectangle(track, BarLeft, 72, BarRight - BarLeft, 4);

                int percent = Math.Min(100, Math.Max(0, Level));
                int width = Math.Max(3, (BarRight - BarLeft) * percent / 100);
                using (var fill = new SolidBrush(accent))
                    g.FillRectangle(fill, BarLeft, 72, width, 4);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) RemoveWheelHook();
            base.Dispose(disposing);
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

        // The name this program uses for a key, in the same spelling TryParse reads.
        public static string KeyName(int virtualKey)
        {
            if (virtualKey >= 0x70 && virtualKey <= 0x87)
                return "F" + (virtualKey - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
            if ((virtualKey >= 'A' && virtualKey <= 'Z') || (virtualKey >= '0' && virtualKey <= '9'))
                return ((char)virtualKey).ToString();
            switch (virtualKey)
            {
                case 0x20: return "Space";
                case 0x09: return "Tab";
                case 0x2D: return "Insert";
                case 0x2E: return "Delete";
                case 0x24: return "Home";
                case 0x23: return "End";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
            }
            return null;
        }

        public static string Format(int modifiers, int virtualKey)
        {
            if (virtualKey == 0) return "";
            var sb = new StringBuilder();
            if ((modifiers & 0x0002) != 0) sb.Append("Ctrl+");
            if ((modifiers & 0x0001) != 0) sb.Append("Alt+");
            if ((modifiers & 0x0004) != 0) sb.Append("Shift+");
            if ((modifiers & 0x0008) != 0) sb.Append("Win+");
            sb.Append(KeyName(virtualKey));
            return sb.ToString();
        }
    }

    // =====================================================================
    //  STARTUP - the logon scheduled task itself, not a flag in a file.
    //  Reading asks Windows; toggling registers or removes the real task, so
    //  the checkbox cannot drift away from what Task Scheduler holds.
    // =====================================================================
    internal static class Startup
    {
        public const string TaskName = "AudioSwitcher";

        public static bool IsEnabled()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + TaskName + "\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(10000)) return false;
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        public static bool Set(bool enabled, out string error)
        {
            error = "";
            string script = Path.Combine(Path.GetTempPath(), "audioswitcher-task.ps1");
            try
            {
                File.WriteAllText(script, enabled ? EnableScript() : DisableScript(), Encoding.UTF8);
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string outText = p.StandardOutput.ReadToEnd();
                    string errText = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(30000))
                    {
                        error = "The task change did not finish.";
                        return false;
                    }
                    if (p.ExitCode != 0)
                    {
                        string detail = (errText + " " + outText).Trim();
                        if (detail.Length > 400) detail = detail.Substring(0, 400);
                        error = detail.Length == 0 ? "Windows refused the change." : detail;
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { File.Delete(script); } catch { }
            }

            // Report what Windows says now, not what we asked for.
            if (IsEnabled() != enabled)
            {
                error = enabled ? "The task was not created." : "The task is still registered.";
                return false;
            }
            return true;
        }

        private static string EnableScript()
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine("$exe = '" + Application.ExecutablePath.Replace("'", "''") + "'");
            sb.AppendLine("$root = '" + Config.AppFolder.Replace("'", "''") + "'");
            sb.AppendLine("$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name");
            sb.AppendLine("$action = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $root");
            sb.AppendLine("$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user");
            sb.AppendLine("$trigger.Delay = 'PT8S'");
            sb.AppendLine("$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -StartWhenAvailable");
            sb.AppendLine("$settings.Hidden = $true");
            sb.AppendLine("$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited");
            sb.AppendLine("Register-ScheduledTask -TaskName 'AudioSwitcher' -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Description 'Switches the default audio output device with a global hotkey.' -Force | Out-Null");
            return sb.ToString();
        }

        private static string DisableScript()
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine("Unregister-ScheduledTask -TaskName 'AudioSwitcher' -Confirm:$false");
            return sb.ToString();
        }
    }

    // =====================================================================
    //  HOTKEYBOX - a text box that records the combination you press in it.
    // =====================================================================
    internal sealed class HotkeyBox : TextBox
    {
        private int modifiers;
        private int virtualKey;

        public HotkeyBox()
        {
            ReadOnly = true;
            ShortcutsEnabled = false;
            Cursor = Cursors.Hand;
            BackColor = SystemColors.Window;
        }

        protected override void OnEnter(EventArgs e)
        {
            base.OnEnter(e);
            Select(0, 0);   // no selected-text highlight on a read-only box
        }

        public string Combination
        {
            get { return HotkeySpec.Format(modifiers, virtualKey); }
            set
            {
                int m, v;
                if (HotkeySpec.TryParse(value, out m, out v)) { modifiers = m; virtualKey = v; }
                else { modifiers = 0; virtualKey = 0; }
                Text = HotkeySpec.Format(modifiers, virtualKey);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Back || key == Keys.Delete)
            {
                modifiers = 0;
                virtualKey = 0;
                Text = "";
                return true;
            }
            if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu ||
                key == Keys.LWin || key == Keys.RWin || key == Keys.None)
                return true;

            int mods = 0;
            if ((keyData & Keys.Control) == Keys.Control) mods |= 0x0002;
            if ((keyData & Keys.Alt) == Keys.Alt) mods |= 0x0001;
            if ((keyData & Keys.Shift) == Keys.Shift) mods |= 0x0004;

            if (mods == 0)
            {
                // A global hotkey needs at least one modifier, or it would eat the key everywhere.
                SystemSounds.Beep.Play();
                return true;
            }
            if (HotkeySpec.KeyName((int)key) == null)
            {
                SystemSounds.Beep.Play();
                return true;
            }

            modifiers = mods;
            virtualKey = (int)key;
            Text = HotkeySpec.Format(modifiers, virtualKey);
            return true;
        }
    }

    // =====================================================================
    //  SETTINGS - everything the ini holds, in a window, applied on Save.
    // =====================================================================
    // =====================================================================
    //  SETTINGS - a real window: sections instead of a wall of fields, and
    //  the devices the machine actually has, each with a switch of its own.
    //  The look follows Windows' own app theme, so it sits next to the
    //  overlay in the same world.
    // =====================================================================

    internal static class Theme
    {
        public static readonly bool Light;
        public static readonly Color Background;
        public static readonly Color Card;
        public static readonly Color CardLine;
        public static readonly Color Text;
        public static readonly Color Muted;
        public static readonly Color Field;
        public static readonly Color Accent;
        public static readonly Color AccentText;
        public static readonly Color Hover;

        static Theme()
        {
            Light = IsLightTheme();
            if (Light)
            {
                Background = Color.FromArgb(246, 247, 249);
                Card = Color.White;
                CardLine = Color.FromArgb(225, 228, 233);
                Text = Color.FromArgb(24, 26, 30);
                Muted = Color.FromArgb(110, 117, 128);
                Field = Color.FromArgb(240, 242, 245);
                Accent = Color.FromArgb(24, 130, 205);
                AccentText = Color.White;
                Hover = Color.FromArgb(233, 236, 240);
            }
            else
            {
                Background = Color.FromArgb(15, 16, 19);
                Card = Color.FromArgb(25, 27, 32);
                CardLine = Color.FromArgb(41, 44, 51);
                Text = Color.FromArgb(240, 242, 246);
                Muted = Color.FromArgb(146, 152, 162);
                Field = Color.FromArgb(33, 36, 42);
                Accent = Color.FromArgb(88, 196, 250);
                AccentText = Color.FromArgb(11, 17, 23);
                Hover = Color.FromArgb(34, 37, 44);
            }
        }

        public static Font Font(float size, bool bold)
        {
            return new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        private static bool IsLightTheme()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object value = key == null ? null : key.GetValue("AppsUseLightTheme");
                    if (value is int) return (int)value != 0;
                }
            }
            catch { }
            return false;
        }

        public static GraphicsPath Round(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class Card : Panel
    {
        public string Title = "";

        public Card()
        {
            DoubleBuffered = true;
            BackColor = Theme.Background;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Theme.Round(bounds, 10))
            using (var fill = new SolidBrush(Theme.Card))
            using (var line = new Pen(Theme.CardLine))
            {
                g.FillPath(fill, path);
                g.DrawPath(line, path);
            }
            if (Title.Length > 0)
            {
                using (Font font = Theme.Font(8.25f, true))
                using (var brush = new SolidBrush(Theme.Muted))
                {
                    g.DrawString(Title.ToUpperInvariant(), font, brush, new PointF(18, 13));
                }
            }
        }
    }

    // A switch, not a checkbox: the whole row is a hit target and the state is
    // readable at a glance.
    internal sealed class Switch : Control
    {
        private bool on;

        public event EventHandler Toggled;

        public Switch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint | ControlStyles.UserMouse
                     | ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(44, 24);
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                Invalidate();
            }
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            on = !on;
            Invalidate();
            if (Toggled != null) Toggled(this, EventArgs.Empty);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Space || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                OnClick(EventArgs.Empty);   // keyboard reaches the switch too
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var track = new Rectangle(0, 1, Width - 1, Height - 3);
            using (GraphicsPath path = Theme.Round(track, track.Height / 2))
            using (var fill = new SolidBrush(on ? Theme.Accent : Theme.Field))
            using (var line = new Pen(on ? Theme.Accent : Theme.CardLine))
            {
                g.FillPath(fill, path);
                g.DrawPath(line, path);
            }
            int knob = track.Height - 6;
            int x = on ? track.Right - knob - 3 : track.Left + 3;
            using (var brush = new SolidBrush(on ? Theme.AccentText : Theme.Muted))
            {
                g.FillEllipse(brush, x, track.Top + 3, knob, knob);
            }
        }
    }

    internal sealed class FlatButton : Button
    {
        public bool Primary;

        public FlatButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
            Font = Theme.Font(9.5f, true);
            BackColor = Theme.Background;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            Color back = Primary ? Theme.Accent : Theme.Field;
            Color fore = Primary ? Theme.AccentText : Theme.Text;
            if (ClientRectangle.Contains(PointToClient(Cursor.Position)) && !Primary) back = Theme.Hover;
            using (GraphicsPath path = Theme.Round(bounds, 8))
            using (var fill = new SolidBrush(back))
            {
                g.FillPath(fill, path);
            }
            TextRenderer.DrawText(g, Text, Font, bounds, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly App app;

        private readonly HotkeyBox outputKey = new HotkeyBox();
        private readonly HotkeyBox inputKey = new HotkeyBox();
        private readonly Switch inputEnabled = new Switch();
        private readonly Switch showOverlay = new Switch();
        private readonly NumericUpDown holdMs = new NumericUpDown();
        private readonly Switch startWithWindows = new Switch();
        private readonly Label taskState = new Label();
        private readonly Panel outputList = new Panel();
        private readonly Panel inputList = new Panel();
        private readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer();

        // id -> "appears in the cycle", kept across list rebuilds so a device
        // coming or going never loses what the person already chose.
        private readonly Dictionary<string, bool> outputOn = new Dictionary<string, bool>();
        private readonly Dictionary<string, bool> inputOn = new Dictionary<string, bool>();
        private string deviceSignature = "";

        private bool loading;

        public SettingsForm(App owner)
        {
            app = owner;
            SuspendLayout();

            Text = "AudioSwitcher settings";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(760, 872);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = Theme.Font(9.5f, false);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildHeader();

            Card hotkeys = NewCard("Hotkeys", 84, 140);
            AddText(hotkeys, "Switch output", 20, 50, 200, Theme.Text, 10f, false);
            StyleHotkey(outputKey, new Rectangle(250, 44, 190, 30));
            hotkeys.Controls.Add(outputKey);

            AddText(hotkeys, "Switch input", 20, 94, 200, Theme.Text, 10f, false);
            inputEnabled.Location = new Point(250, 91);
            inputEnabled.Toggled += delegate { UpdateInputState(); };
            hotkeys.Controls.Add(inputEnabled);
            StyleHotkey(inputKey, new Rectangle(310, 88, 190, 30));
            hotkeys.Controls.Add(inputKey);
            AddText(hotkeys, "Click a box and press the keys: Ctrl, Alt, Shift or Win plus a letter, digit or F1-F24. Backspace clears a box.",
                20, 116, 660, Theme.Muted, 8.5f, false);

            Card outputs = NewCard("Output devices", 232, 190);
            AddText(outputs, "Switch a device off to keep it out of the cycle. Everything on a new machine starts switched on.",
                20, 36, 660, Theme.Muted, 8.5f, false);
            StyleList(outputList, new Rectangle(12, 60, 688, 118));
            outputs.Controls.Add(outputList);

            Card inputs = NewCard("Input devices", 430, 190);
            AddText(inputs, "The microphone side. A device switched off here never becomes the default microphone.",
                20, 36, 660, Theme.Muted, 8.5f, false);
            StyleList(inputList, new Rectangle(12, 60, 688, 118));
            inputs.Controls.Add(inputList);

            Card overlayCard = NewCard("Overlay", 628, 84);
            AddText(overlayCard, "Show the overlay when switching", 20, 44, 320, Theme.Text, 10f, false);
            showOverlay.Location = new Point(360, 40);
            overlayCard.Controls.Add(showOverlay);
            AddText(overlayCard, "Stays up for", 430, 44, 90, Theme.Text, 10f, false);
            holdMs.Bounds = new Rectangle(520, 38, 70, 28);
            holdMs.Minimum = 200;
            holdMs.Maximum = 15000;
            holdMs.Increment = 100;
            holdMs.BorderStyle = BorderStyle.None;
            holdMs.BackColor = Theme.Field;
            holdMs.ForeColor = Theme.Text;
            holdMs.Font = Theme.Font(10f, false);
            overlayCard.Controls.Add(holdMs);
            AddText(overlayCard, "ms", 596, 44, 40, Theme.Muted, 9f, false);

            Card windowsCard = NewCard("Windows", 720, 84);
            AddText(windowsCard, "Start with Windows", 20, 44, 200, Theme.Text, 10f, false);
            startWithWindows.Location = new Point(220, 40);
            windowsCard.Controls.Add(startWithWindows);
            taskState.AutoSize = false;
            taskState.Bounds = new Rectangle(280, 46, 410, 22);
            taskState.ForeColor = Theme.Muted;
            taskState.Font = Theme.Font(9f, false);
            windowsCard.Controls.Add(taskState);

            var openIni = new FlatButton();
            openIni.Text = "Open the ini file";
            openIni.Bounds = new Rectangle(24, 818, 150, 36);
            openIni.Click += delegate { app.OpenConfigFile(); };
            Controls.Add(openIni);

            var reload = new FlatButton();
            reload.Text = "Reload from file";
            reload.Bounds = new Rectangle(184, 818, 150, 36);
            reload.Click += delegate { app.ReloadConfig(); LoadFromConfig(); };
            Controls.Add(reload);

            var save = new FlatButton();
            save.Primary = true;
            save.Text = "Save and apply";
            save.Bounds = new Rectangle(594, 818, 142, 36);
            save.Click += SaveClicked;
            Controls.Add(save);

            var cancel = new FlatButton();
            cancel.Text = "Cancel";
            cancel.Bounds = new Rectangle(494, 818, 88, 36);
            cancel.Click += delegate { Close(); };
            Controls.Add(cancel);

            AcceptButton = save;
            CancelButton = cancel;

            refresh.Interval = 1500;
            refresh.Tick += delegate { RefreshDevices(false); };

            ResumeLayout(false);
            PerformLayout();
        }

        private void BuildHeader()
        {
            var icon = new PictureBox();
            icon.Bounds = new Rectangle(24, 20, 34, 34);
            icon.SizeMode = PictureBoxSizeMode.Zoom;
            try { icon.Image = Icon.ExtractAssociatedIcon(Application.ExecutablePath).ToBitmap(); } catch { }
            Controls.Add(icon);

            AddText(this, "AudioSwitcher", 68, 16, 400, Theme.Text, 15f, true);
            AddText(this, "Settings", 68, 42, 400, Theme.Muted, 9.5f, false);
        }

        private Card NewCard(string title, int top, int height)
        {
            var card = new Card();
            card.Title = title;
            card.Bounds = new Rectangle(24, top, 712, height);
            Controls.Add(card);
            return card;
        }

        private static Label AddText(Control parent, string text, int x, int y, int width, Color color, float size, bool bold)
        {
            var label = new Label();
            label.Text = text;
            label.AutoSize = false;
            label.Bounds = new Rectangle(x, y, width, 22);
            label.ForeColor = color;
            label.Font = Theme.Font(size, bold);
            label.BackColor = parent is Card ? Theme.Card : Theme.Background;
            parent.Controls.Add(label);
            return label;
        }

        private static void StyleHotkey(HotkeyBox box, Rectangle bounds)
        {
            box.Bounds = bounds;
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Theme.Field;
            box.ForeColor = Theme.Text;
            box.Font = Theme.Font(10.5f, false);
            box.TextAlign = HorizontalAlignment.Center;
        }

        private static void StyleList(Panel list, Rectangle bounds)
        {
            list.Bounds = bounds;
            list.AutoScroll = true;
            list.BackColor = Theme.Card;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Theme.Light) return;
            try
            {
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE on Windows 10 and 11: the
                // title bar follows the window instead of fighting it.
                int on = 1;
                DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LoadFromConfig();
            refresh.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            refresh.Stop();
            base.OnFormClosed(e);
        }

        private void UpdateInputState()
        {
            inputKey.Enabled = inputEnabled.Checked;
            inputKey.BackColor = inputEnabled.Checked ? Theme.Field : Theme.Card;
            inputKey.ForeColor = inputEnabled.Checked ? Theme.Text : Theme.Muted;
        }

        private void LoadFromConfig()
        {
            loading = true;
            try
            {
                outputKey.Combination = Config.Hotkey;
                inputEnabled.Checked = !string.IsNullOrEmpty(Config.HotkeyInput);
                inputKey.Combination = Config.HotkeyInput;
                showOverlay.Checked = Config.ShowOverlay;

                int hold = Config.HoldMs;
                if (hold < holdMs.Minimum) hold = (int)holdMs.Minimum;
                if (hold > holdMs.Maximum) hold = (int)holdMs.Maximum;
                holdMs.Value = hold;

                // The switch follows the real scheduled task, so a task removed
                // by hand shows up here as off.
                bool registered = Startup.IsEnabled();
                startWithWindows.Checked = registered;
                taskState.Text = registered
                    ? "Logon task 'AudioSwitcher' is registered."
                    : "No logon task is registered.";

                outputOn.Clear();
                inputOn.Clear();
                deviceSignature = "";
                RefreshDevices(true);
            }
            finally
            {
                loading = false;
                UpdateInputState();
                // once more after the layout settles, so the box matches the switch
                BeginInvoke((MethodInvoker)delegate { UpdateInputState(); });
            }
        }

        private void RefreshDevices(bool force)
        {
            List<AudioDevice> outputs = Audio.Devices(EDataFlow.Render);
            List<AudioDevice> inputs = Audio.Devices(EDataFlow.Capture);

            var signature = new StringBuilder();
            foreach (AudioDevice device in outputs) signature.Append("o").Append(device.Id).Append(device.Name).Append('|');
            foreach (AudioDevice device in inputs) signature.Append("i").Append(device.Id).Append(device.Name).Append('|');
            if (!force && signature.ToString() == deviceSignature) return;
            deviceSignature = signature.ToString();

            Fill(outputList, outputs, outputOn, Config.Devices, Config.Exclude);
            Fill(inputList, inputs, inputOn, Config.DevicesInput, Config.ExcludeInput);
        }

        private void Fill(Panel list, List<AudioDevice> devices, Dictionary<string, bool> states, List<string> include, List<string> exclude)
        {
            list.SuspendLayout();
            list.Controls.Clear();
            int index = 0;
            if (devices.Count == 0)
            {
                AddText(list, "No devices found.", 8, 8, 400, Theme.Muted, 9f, false);
            }
            foreach (AudioDevice device in devices)
            {
                bool on;
                if (states.TryGetValue(device.Id, out on))
                {
                    // keep what the person chose while the list refreshes
                }
                else
                {
                    on = Wanted(device, include, exclude);
                    states[device.Id] = on;
                }
                list.Controls.Add(Row(device, on, states, index));
                index++;
            }
            list.ResumeLayout();
        }

        // A device is in the cycle unless it is named in the exclude list, or an
        // include list exists and does not name it.
        private static bool Wanted(AudioDevice device, List<string> include, List<string> exclude)
        {
            foreach (string name in exclude)
            {
                if (device.Matches(name)) return false;
            }
            if (include.Count == 0) return true;
            foreach (string name in include)
            {
                if (device.Matches(name)) return true;
            }
            return false;
        }

        private Control Row(AudioDevice device, bool on, Dictionary<string, bool> states, int index)
        {
            var row = new Panel();
            row.Bounds = new Rectangle(0, index * 44, 656, 42);
            row.BackColor = Theme.Card;

            string subtitle = device.AdapterName;
            if (subtitle.Length == 0) subtitle = device.Name;
            if (string.Equals(subtitle, device.ShortName, StringComparison.OrdinalIgnoreCase)) subtitle = device.Name;

            var title = new Label();
            title.Text = device.ShortName;
            title.AutoSize = false;
            title.Bounds = new Rectangle(8, 3, 520, 20);
            title.ForeColor = Theme.Text;
            title.Font = Theme.Font(10f, false);
            title.BackColor = Theme.Card;
            row.Controls.Add(title);

            var sub = new Label();
            sub.Text = subtitle;
            sub.AutoSize = false;
            sub.Bounds = new Rectangle(8, 22, 520, 18);
            sub.ForeColor = Theme.Muted;
            sub.Font = Theme.Font(8.25f, false);
            sub.BackColor = Theme.Card;
            row.Controls.Add(sub);

            var toggle = new Switch();
            toggle.Bounds = new Rectangle(600, 9, 44, 24);
            toggle.BackColor = Theme.Card;
            toggle.Checked = on;
            toggle.Toggled += delegate { states[device.Id] = toggle.Checked; };
            row.Controls.Add(toggle);

            // The row is the hit target, not just the switch.
            EventHandler flip = delegate { toggle.Checked = !toggle.Checked; states[device.Id] = toggle.Checked; };
            row.MouseEnter += delegate { row.BackColor = Theme.Hover; title.BackColor = Theme.Hover; sub.BackColor = Theme.Hover; toggle.BackColor = Theme.Hover; };
            row.MouseLeave += delegate { row.BackColor = Theme.Card; title.BackColor = Theme.Card; sub.BackColor = Theme.Card; toggle.BackColor = Theme.Card; };
            row.Cursor = Cursors.Hand;
            row.Click += flip;
            title.Click += flip;
            sub.Click += flip;

            return row;
        }

        private void SaveClicked(object sender, EventArgs e)
        {
            if (loading) return;

            string output = outputKey.Combination;
            int m, v;
            if (output.Length == 0 || !HotkeySpec.TryParse(output, out m, out v))
            {
                MessageBox.Show(this, "The output hotkey is empty or not a valid combination.",
                    "AudioSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string input = inputEnabled.Checked ? inputKey.Combination : "";
            if (inputEnabled.Checked)
            {
                if (input.Length == 0 || !HotkeySpec.TryParse(input, out m, out v))
                {
                    MessageBox.Show(this, "Turn input switching off, or give it a valid combination.",
                        "AudioSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "The two hotkeys must be different.",
                        "AudioSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            // Start with Windows first: it is the one change that talks to Windows
            // and can fail, and a failure should leave the rest of the dialog open.
            bool wantTask = startWithWindows.Checked;
            if (wantTask != Startup.IsEnabled())
            {
                string error;
                if (!Startup.Set(wantTask, out error))
                {
                    MessageBox.Show(this, "Windows did not change the logon task:\n\n" + error,
                        "AudioSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    bool now = Startup.IsEnabled();
                    startWithWindows.Checked = now;
                    taskState.Text = now ? "Logon task 'AudioSwitcher' is registered." : "No logon task is registered.";
                    return;
                }
                taskState.Text = wantTask ? "Logon task 'AudioSwitcher' is registered." : "No logon task is registered.";
            }

            Config.Hotkey = output;
            Config.HotkeyInput = input;
            Config.ShowOverlay = showOverlay.Checked;
            Config.HoldMs = (int)holdMs.Value;

            // The lists replace the typed filters: a device that is switched off
            // goes into the exclude list, and anything excluded that is not in
            // front of us right now is kept.
            Config.Devices = new List<string>();
            Config.DevicesInput = new List<string>();
            Config.Exclude = Excluded(EDataFlow.Render, outputOn, Config.Exclude);
            Config.ExcludeInput = Excluded(EDataFlow.Capture, inputOn, Config.ExcludeInput);

            string problem = app.ApplySettings();
            if (problem.Length > 0)
            {
                MessageBox.Show(this, problem, "AudioSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Close();
        }

        private static List<string> Excluded(EDataFlow flow, Dictionary<string, bool> states, List<string> previous)
        {
            var result = new List<string>();
            var present = new List<AudioDevice>();
            foreach (AudioDevice device in Audio.Devices(flow))
            {
                present.Add(device);
                bool on;
                if (states.TryGetValue(device.Id, out on) && !on) result.Add(device.Name);
            }
            // Keep exclusions for devices that are not plugged in right now.
            foreach (string name in previous)
            {
                bool known = false;
                foreach (AudioDevice device in present)
                {
                    if (device.Matches(name)) { known = true; break; }
                }
                if (!known && !result.Contains(name)) result.Add(name);
            }
            return result;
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

        private NotifyIcon tray;
        private SettingsForm settings;
        private FileSystemWatcher configWatcher;
        private System.Windows.Forms.Timer configTimer;
        private DateTime selfSaved = DateTime.MinValue;

        public App(bool openSettings)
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

            CreateTray();
            WatchConfigFile();

            string problem = ReRegisterHotkeys();
            if (problem.Length > 0)
            {
                Log(problem.Replace("\r\n", " "));
                if (tray != null)
                {
                    tray.BalloonTipTitle = "AudioSwitcher";
                    tray.BalloonTipText = "A hotkey could not be registered. Click the tray icon to change it.";
                    tray.ShowBalloonTip(6000);
                }
            }

            Log("Started. Output hotkey " + Config.Hotkey + ", input hotkey " + (Config.HotkeyInput == "" ? "off" : Config.HotkeyInput) + ".");

            if (openSettings) OpenSettings();
        }

        private void CreateTray()
        {
            tray = new NotifyIcon();
            try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { tray.Icon = SystemIcons.Application; }
            tray.Text = "AudioSwitcher";

            var menu = new ContextMenuStrip();
            menu.Items.Add("Settings...", null, delegate { OpenSettings(); });
            menu.Items.Add("Open AudioSwitcher.ini", null, delegate { OpenConfigFile(); });
            menu.Items.Add("Reload configuration", null, delegate { ReloadConfig(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ExitApp(); });
            tray.ContextMenuStrip = menu;

            tray.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) OpenSettings();
            };
            tray.Visible = true;
        }

        public void OpenSettings()
        {
            try
            {
                if (settings == null || settings.IsDisposed)
                {
                    SettingsForm form = new SettingsForm(this);
                    form.FormClosed += delegate { settings = null; };
                    settings = form;
                }
                settings.Show();
                if (settings.WindowState == FormWindowState.Minimized)
                    settings.WindowState = FormWindowState.Normal;
                settings.Activate();
                settings.BringToFront();
            }
            catch (Exception ex)
            {
                Log("Could not open the settings window: " + ex.Message);
            }
        }

        public void OpenConfigFile()
        {
            try
            {
                if (!File.Exists(Config.ConfigPath)) Config.Save();
                Process.Start("notepad.exe", "\"" + Config.ConfigPath + "\"");
            }
            catch (Exception ex)
            {
                Log("Could not open the ini file: " + ex.Message);
            }
        }

        // Re-reads the file, so a hand edit takes effect without a restart.
        public void ReloadConfig()
        {
            Config.Load();
            string problem = ReRegisterHotkeys();
            Log("Configuration reloaded from " + Config.ConfigPath + (problem.Length > 0 ? " (" + problem.Replace("\r\n", " ") + ")" : "."));
        }

        // Writes the ini and puts the change into effect right away.
        public string ApplySettings()
        {
            selfSaved = DateTime.UtcNow;
            Config.Save();
            string problem = ReRegisterHotkeys();
            if (problem.Length == 0)
                Log("Settings applied. Output hotkey " + Config.Hotkey + ", input hotkey " + (Config.HotkeyInput == "" ? "off" : Config.HotkeyInput) + ".");
            else
                Log("Settings saved but a hotkey is not active: " + problem.Replace("\r\n", " "));
            return problem;
        }

        // Unregisters both, then registers what the config asks for now.
        public string ReRegisterHotkeys()
        {
            try { hotkey.Unregister(); } catch { }

            var problems = new List<string>();
            int modifiers, virtualKey;
            bool outputOk = HotkeySpec.TryParse(Config.Hotkey, out modifiers, out virtualKey)
                            && hotkey.Register(modifiers, virtualKey, HotkeyWindow.OutputId);
            if (!outputOk)
                problems.Add("The output hotkey \"" + Config.Hotkey + "\" could not be registered. Another program may already be using it.");

            if (!string.IsNullOrEmpty(Config.HotkeyInput))
            {
                bool inputOk = HotkeySpec.TryParse(Config.HotkeyInput, out modifiers, out virtualKey)
                               && hotkey.Register(modifiers, virtualKey, HotkeyWindow.InputId);
                if (!inputOk)
                    problems.Add("The input hotkey \"" + Config.HotkeyInput + "\" could not be registered. Another program may already be using it.");
            }

            return problems.Count == 0 ? "" : string.Join("\r\n", problems.ToArray());
        }

        private void WatchConfigFile()
        {
            try
            {
                configWatcher = new FileSystemWatcher(Config.AppFolder, "AudioSwitcher.ini");
                configWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName;
                configWatcher.Changed += OnConfigFileChanged;
                configWatcher.Created += OnConfigFileChanged;

                configTimer = new System.Windows.Forms.Timer();
                configTimer.Interval = 700;
                configTimer.Tick += delegate
                {
                    configTimer.Stop();
                    // Our own save already applied; do not undo it a moment later.
                    if ((DateTime.UtcNow - selfSaved).TotalSeconds < 2) return;
                    ReloadConfig();
                };

                configWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                Log("Could not watch the ini file: " + ex.Message);
            }
        }

        private void OnConfigFileChanged(object sender, FileSystemEventArgs e)
        {
            if (configTimer == null) return;
            try
            {
                configTimer.Stop();
                configTimer.Start();
            }
            catch { }
        }

        private void ExitApp()
        {
            if (tray != null) tray.Visible = false;
            Application.Exit();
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
            Log("Hotkey press received: " + (id == HotkeyWindow.InputId ? "input" : "output"));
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
        // "Speaker" and "speakers" are the same word to a reader, so a plain string
        // compare is not enough: case, spaces and a plural s are ignored when
        // deciding whether two names would look alike on screen.
        private static string NameKey(string name)
        {
            var key = new StringBuilder();
            foreach (char c in (name ?? "").ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) key.Append(c);
            }
            string text = key.ToString();
            if (text.Length > 1 && text.EndsWith("s", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 1);
            return text;
        }

        private static string DisplayNameFor(AudioDevice device, List<AudioDevice> devices)
        {
            string key = NameKey(device.ShortName);
            int sameShortName = 0;
            foreach (AudioDevice other in devices)
            {
                if (NameKey(other.ShortName) == key)
                    sameShortName++;
            }
            if (sameShortName <= 1) return device.ShortName;

            // Two devices with the same short name: lead with the hardware, not
            // with the word they share.
            string adapter = device.AdapterName;
            if (adapter.Length == 0) return device.Name;

            // Compare adapters only against the devices this one is confused with.
            // A second Realtek endpoint elsewhere in the list does not matter here.
            foreach (AudioDevice other in devices)
            {
                if (ReferenceEquals(other, device)) continue;
                if (NameKey(other.ShortName) != key) continue;
                if (string.Equals(other.AdapterName, adapter, StringComparison.OrdinalIgnoreCase))
                    return device.Name;   // even the adapters collide: keep the whole name
            }
            return adapter;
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
                        overlay.ShowPanel(DisplayNameFor(only, devices), Detail(onlyLevel, channel), onlyLevel, Config.HoldMs, false, channel == Channel.Input, only.Name);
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
                if (!string.IsNullOrEmpty(targetName))                {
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
                    overlay.ShowPanel(DisplayNameFor(next, devices), Detail(target, channel), target, Config.HoldMs, false, channel == Channel.Input, next.Name);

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
            overlay.ShowPanel("Audio switch failed", message, -1, 3000, true, channel == Channel.Input, "");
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
                if (configWatcher != null)
                {
                    try { configWatcher.EnableRaisingEvents = false; } catch { }
                    configWatcher.Dispose();
                    configWatcher = null;
                }
                if (configTimer != null)
                {
                    configTimer.Dispose();
                    configTimer = null;
                }
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.Dispose();
                    tray = null;
                }
                if (settings != null)
                {
                    try { settings.Dispose(); } catch { }
                    settings = null;
                }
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

            bool openSettings = args != null && args.Length > 0 && args[0] == "--settings";

            bool created;
            using (var mutex = new Mutex(true, @"Local\AudioSwitcher", out created))
            {
                if (!created) return;    // one copy only

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var app = new App(openSettings);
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
            report.AppendLine("Start with Windows (logon task registered)=" + (Startup.IsEnabled() ? "yes" : "no"));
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
