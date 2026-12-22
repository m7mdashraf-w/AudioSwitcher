<#
  AudioSwitcher uninstaller.
  Stops the app, removes the scheduled task and the Start Menu shortcut, and
  deletes the files it created. Pass -KeepSettings to leave AudioSwitcher.ini
  and state.ini behind.
#>

param([switch]$KeepSettings)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$taskName = 'AudioSwitcher'

Get-Process AudioSwitcher -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}

$shortcutPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Audio Switcher.lnk'
if (Test-Path $shortcutPath) { Remove-Item $shortcutPath -Force }

$remove = @('AudioSwitcher.exe', 'AudioSwitcher.log')
if (-not $KeepSettings) { $remove += 'AudioSwitcher.ini'; $remove += 'state.ini' }
foreach ($name in $remove) {
    $path = Join-Path $root $name
    if (Test-Path $path) { Remove-Item $path -Force }
}

'Task removed    : ' + (-not [bool](Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue))
'Shortcut removed: ' + (-not (Test-Path $shortcutPath))
'Still running   : ' + @(Get-Process AudioSwitcher -ErrorAction SilentlyContinue).Count
