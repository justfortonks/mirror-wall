# On a Windows CI runner, run both self-contained distributions without an installed receiver.
[CmdletBinding()]
param(
    [Alias('ZipPath')][string]$Zip = (Join-Path $PSScriptRoot '..\dist\MirrorWallLite-Windows.zip'),
    [Alias('ExePath', 'Launcher')][string]$Exe = (Join-Path $PSScriptRoot '..\dist\MirrorWallLite.exe')
)
$ErrorActionPreference = 'Stop'
$archive = (Get-Item -LiteralPath $Zip).FullName
$single = (Get-Item -LiteralPath $Exe).FullName
$temp = Join-Path ([IO.Path]::GetTempPath()) ("Mirror Wall Lite smoke " + [guid]::NewGuid().ToString('N'))
$root = Join-Path $env:LOCALAPPDATA 'MirrorWallLite'

function Test-LiteDistribution([string]$Executable, [string]$AppFolder, [bool]$Launcher) {
    $info = [Diagnostics.ProcessStartInfo]::new($Executable)
    $info.UseShellExecute = $false
    $info.ArgumentList.Add('--self-test')
    $process = [Diagnostics.Process]::Start($info)
    try {
        $timedOut = -not $process.WaitForExit(90000)
        if ($timedOut) {
            $process.Kill($true)
            $process.WaitForExit()
        }
        $receiver = [IO.Path]::GetFullPath((Join-Path $AppFolder 'receiver\uxplay.exe'))
        $left = Get-Process -Name uxplay -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $receiver }
        if ($left) { throw "Receiver still running in $AppFolder" }
        if ($Launcher -and (Test-Path -LiteralPath $root)) { throw "Launcher left $root behind" }
        if ($timedOut) { throw "Timed out running $Executable" }
        if ($process.ExitCode -ne 0) { throw "Self-test failed with exit code $($process.ExitCode) for $Executable" }
        Write-Host "Self-test and cleanup passed for $Executable"
    }
    finally { $process.Dispose() }
}

try {
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $temp)
    $app = Join-Path $temp 'MirrorWall Lite'
    Test-LiteDistribution (Join-Path $app 'MirrorWallLite.exe') $app $false
    Test-LiteDistribution $single (Join-Path $root 'app') $true
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
