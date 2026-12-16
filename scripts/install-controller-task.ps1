$ErrorActionPreference = 'Continue'

# Self-elevate. Run from the account that will use the tray app.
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
$out = Join-Path $data 'install-log.txt'
Remove-Item $out -ErrorAction SilentlyContinue
"=== INSTALL $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') ===" | Out-File -FilePath $out -Encoding UTF8

try {
    $exe = Join-Path $dir 'GpuFanController.exe'
    if (-not (Test-Path $exe)) {
        throw "GpuFanController.exe was not found next to this script. Run this from a build or release folder."
    }

    $config = Join-Path $dir 'fan-curves.ini'
    $example = Join-Path $dir 'fan-curves.example.ini'
    if (-not (Test-Path $config) -and (Test-Path $example)) {
        Copy-Item -LiteralPath $example -Destination $config
        "Created fan-curves.ini from the example config." | Out-File -FilePath $out -Append -Encoding UTF8
    }

    $trayExe = Join-Path $dir 'FanTray.exe'
    if (Test-Path $trayExe) {
        $startup = [Environment]::GetFolderPath('Startup')
        if (-not (Test-Path $startup)) {
            New-Item -ItemType Directory -Path $startup -Force | Out-Null
        }
        $shortcutPath = Join-Path $startup 'Fan Controller.lnk'
        $ws = New-Object -ComObject WScript.Shell
        $shortcut = $ws.CreateShortcut($shortcutPath)
        $shortcut.TargetPath = $trayExe
        $shortcut.WorkingDirectory = $dir
        $shortcut.Description = 'Fan curve editor'
        $icon = Join-Path $dir 'fan.ico'
        if (Test-Path $icon) {
            $shortcut.IconLocation = "$icon,0"
        } else {
            $shortcut.IconLocation = "$trayExe,0"
        }
        $shortcut.Save()
        "Tray startup shortcut created: $shortcutPath" | Out-File -FilePath $out -Append -Encoding UTF8
    } else {
        "FanTray.exe not found; skipping tray startup shortcut." | Out-File -FilePath $out -Append -Encoding UTF8
    }

    $action = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $dir
    $taskPrincipal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest

    $trigger = New-ScheduledTaskTrigger -AtStartup
    try {
        $trigger.Delay = 'PT1M'
    } catch {
        "Startup trigger delay could not be set: $($_.Exception.Message)" | Out-File -FilePath $out -Append -Encoding UTF8
    }

    try {
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
    } catch {
        "Unlimited execution time setting failed, using fallback: $($_.Exception.Message)" | Out-File -FilePath $out -Append -Encoding UTF8
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew
    }

    Register-ScheduledTask -TaskName 'GpuFanController' -Action $action -Trigger $trigger -Principal $taskPrincipal -Settings $settings -Force | Out-Null
    Enable-ScheduledTask -TaskName 'GpuFanController' -ErrorAction SilentlyContinue | Out-Null
    "Main task registered and enabled." | Out-File -FilePath $out -Append -Encoding UTF8

    $restoreAction = New-ScheduledTaskAction -Execute $exe -Argument '--restore' -WorkingDirectory $dir
    $restoreSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 2) -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskName 'GpuFanControllerRestore' -Action $restoreAction -Principal $taskPrincipal -Settings $restoreSettings -Force | Out-Null
    "Restore task registered." | Out-File -FilePath $out -Append -Encoding UTF8

    Start-ScheduledTask -TaskName 'GpuFanController'
    Start-Sleep -Seconds 12

    $task = Get-ScheduledTask -TaskName 'GpuFanController' -ErrorAction SilentlyContinue
    $info = Get-ScheduledTaskInfo -TaskName 'GpuFanController' -ErrorAction SilentlyContinue
    "Main task state: $($task.State); LastTaskResult: $($info.LastTaskResult); LastRunTime: $($info.LastRunTime)" | Out-File -FilePath $out -Append -Encoding UTF8
    $proc = Get-Process 'GpuFanController' -ErrorAction SilentlyContinue
    if ($proc) {
        ($proc | Select-Object Id, SessionId, StartTime, Path | Format-Table -AutoSize | Out-String) | Out-File -FilePath $out -Append -Encoding UTF8
    } else {
        "No GpuFanController process found." | Out-File -FilePath $out -Append -Encoding UTF8
    }
    "Task action: $($task.Actions | ForEach-Object { $_.Execute + ' ' + $_.Arguments })" | Out-File -FilePath $out -Append -Encoding UTF8
    "Task trigger: $($task.Triggers | ForEach-Object { $_.CimClass.CimClassName + ' Delay=' + $_.Delay })" | Out-File -FilePath $out -Append -Encoding UTF8
} catch {
    "INSTALL ERROR: $($_.Exception.Message)" | Out-File -FilePath $out -Append -Encoding UTF8
}
"=== INSTALL DONE ===" | Out-File -FilePath $out -Append -Encoding UTF8
