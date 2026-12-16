$ErrorActionPreference = 'Continue'

# Self-elevate.
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    try {
        $ps = (Get-Process -Id $PID).Path
        $arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}"' -f $PSCommandPath
        Start-Process -FilePath $ps -ArgumentList $arguments -Verb RunAs
    } catch {
        Write-Host 'Administrator privileges are required.'
    }
    exit
}

$dir = $PSScriptRoot
$data = Join-Path $dir 'data'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$out = Join-Path $data 'uninstall-log.txt'
Remove-Item $out -ErrorAction SilentlyContinue
"=== UNINSTALL $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') ===" | Out-File -FilePath $out -Encoding UTF8

try {
    $stopFlag = Join-Path $data 'stop.flag'
    Set-Content -LiteralPath $stopFlag -Value 'stop' -Encoding ASCII
    Start-Sleep -Seconds 3
    $restoreTask = Get-ScheduledTask -TaskName 'GpuFanControllerRestore' -ErrorAction SilentlyContinue
    if ($restoreTask) {
        Start-ScheduledTask -TaskName 'GpuFanControllerRestore'
        Start-Sleep -Seconds 3
    }
    Unregister-ScheduledTask -TaskName 'GpuFanController' -Confirm:$false -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName 'GpuFanControllerRestore' -Confirm:$false -ErrorAction SilentlyContinue
    "Scheduled tasks removed." | Out-File -FilePath $out -Append -Encoding UTF8

    $startup = [Environment]::GetFolderPath('Startup')
    $shortcutPath = Join-Path $startup 'Fan Controller.lnk'
    if (Test-Path $shortcutPath) {
        Remove-Item -LiteralPath $shortcutPath -Force
        "Startup shortcut removed: $shortcutPath" | Out-File -FilePath $out -Append -Encoding UTF8
    }

    Get-Process 'FanTray' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    "Tray process stopped (if it was running)." | Out-File -FilePath $out -Append -Encoding UTF8
} catch {
    "UNINSTALL ERROR: $($_.Exception.Message)" | Out-File -FilePath $out -Append -Encoding UTF8
}
"=== UNINSTALL DONE: delete this folder after confirming the tray is gone and both fans are automatic. ===" | Out-File -FilePath $out -Append -Encoding UTF8
