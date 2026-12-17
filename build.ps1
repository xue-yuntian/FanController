[CmdletBinding()]
param(
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) {
    throw "C# compiler not found: $csc. Windows 10/11 with .NET Framework 4.x is required."
}

if ($Clean -and (Test-Path $dist)) {
    Remove-Item -LiteralPath $dist -Recurse -Force
}
New-Item -ItemType Directory -Path $dist -Force | Out-Null

$icon = Join-Path $root 'assets\fan.ico'
$manifest = Join-Path $root 'src\app.manifest'
$common = @('/nologo', '/platform:x64', '/optimize+', '/codepage:65001', ('/win32icon:' + $icon))
$references = @('/r:System.dll', '/r:System.Core.dll')

$controllerArgs = $common + @(
    '/target:exe',
    ('/win32manifest:' + $manifest),
    ('/out:' + (Join-Path $dist 'GpuFanController.exe'))
) + $references + @(
    (Join-Path $root 'src\Program.cs'),
    (Join-Path $root 'src\FanConfig.cs'),
    (Join-Path $root 'src\AssemblyInfo.cs')
)

$trayArgs = $common + @(
    '/target:winexe',
    ('/out:' + (Join-Path $dist 'FanTray.exe')),
    '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll'
) + $references + @(
    (Join-Path $root 'src\FanTray.cs'),
    (Join-Path $root 'src\FanConfig.cs'),
    (Join-Path $root 'src\AssemblyInfo.cs')
)

Write-Host 'Compiling GpuFanController.exe...'
& $csc @controllerArgs
if ($LASTEXITCODE -ne 0) {
    throw 'Compiling GpuFanController.exe failed.'
}

Write-Host 'Compiling FanTray.exe...'
& $csc @trayArgs
if ($LASTEXITCODE -ne 0) {
    throw 'Compiling FanTray.exe failed.'
}

$copyFiles = @(
    'assets\fan.ico',
    'assets\fan-gray.ico',
    'assets\fan-red.ico',
    'config\fan-curves.example.ini',
    'scripts\install-controller-task.ps1',
    'scripts\Install-GpuFanControl.cmd',
    'scripts\Uninstall-GpuFanControl.ps1',
    'scripts\Uninstall-GpuFanControl.cmd',
    'scripts\Start-GpuFanControl.cmd',
    'scripts\Stop-GpuFanControl.cmd',
    'scripts\Restore-GpuFanAuto.cmd',
    'scripts\Disable-GpuFanAutoStart.cmd',
    'QUICKSTART.txt',
    'LICENSE'
)
foreach ($relative in $copyFiles) {
    $source = Join-Path $root $relative
    if (Test-Path $source) {
        Copy-Item -LiteralPath $source -Destination (Join-Path $dist (Split-Path $relative -Leaf)) -Force
    }
}

Write-Host ''
Write-Host ("Build complete: {0}" -f $dist)
Write-Host 'Contents:'
Get-ChildItem -LiteralPath $dist | Select-Object Name, Length | Format-Table -AutoSize
