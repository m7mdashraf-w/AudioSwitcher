<#
  AudioSwitcher installer.
  Registers the logon scheduled task, adds a Start Menu shortcut and starts the
  app. Run it after build.ps1, and again if you move the folder.
#>

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $root 'AudioSwitcher.exe'
$taskName = 'AudioSwitcher'

if (-not (Test-Path $exe)) {
    throw 'AudioSwitcher.exe is not here. Run build.ps1 first.'
}

# stop a copy that is already running, so the scheduled one starts clean
Get-Process AudioSwitcher -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

$action = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $root
$trigger = New-ScheduledTaskTrigger -AtLogOn -User ($env:USERDOMAIN + '\' + $env:USERNAME)
$trigger.Delay = 'PT8S'
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew `
    -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -StartWhenAvailable
$settings.Hidden = $true
$principal = New-ScheduledTaskPrincipal -UserId ($env:USERDOMAIN + '\' + $env:USERNAME) -LogonType Interactive -RunLevel Limited

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings `
    -Principal $principal -Description 'Switches the default audio output device with a global hotkey.' -Force | Out-Null

$shortcutPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Audio Switcher.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $root
$shortcut.Description = 'Switch the default audio output device'
$shortcut.Save()

Start-Process -FilePath $exe
Start-Sleep -Seconds 2

'Task     : ' + $taskName + ' (' + (Get-ScheduledTask -TaskName $taskName).State + ')'
'Shortcut : ' + $shortcutPath
'Running  : ' + @(Get-Process AudioSwitcher -ErrorAction SilentlyContinue).Count + ' instance(s)'
