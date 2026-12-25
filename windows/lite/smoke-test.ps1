# Run both portable distributions on a Windows CI runner with only OS DLLs on PATH.
[CmdletBinding()]
param(
    [Alias('ZipPath')][string]$Zip = (Join-Path $PSScriptRoot '..\dist\MirrorWallLite-Windows.zip'),
    [Alias('ExePath', 'Launcher')][string]$Exe = (Join-Path $PSScriptRoot '..\dist\MirrorWallLite.exe')
)
$ErrorActionPreference = 'Stop'
$archive = (Get-Item -LiteralPath $Zip).FullName
$single = (Get-Item -LiteralPath $Exe).FullName
$temp = Join-Path ([IO.Path]::GetTempPath()) ("Mirror Wall Lite 測試 " + [guid]::NewGuid().ToString('N'))
$root = Join-Path $env:LOCALAPPDATA 'MirrorWallLite'

function Test-LiteDistribution([string]$Executable, [string]$AppFolder, [bool]$Launcher) {
    $info = [Diagnostics.ProcessStartInfo]::new($Executable)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $temp
    $info.Environment['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
    $log = Join-Path $temp "test-$Launcher.log"
    $info.Environment['MIRRORWALL_LITE_SELFTEST_LOG'] = $log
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
        if (-not (Test-Path -LiteralPath $log)) { throw "No self-test log from $Executable" }
        if (-not (Select-String -LiteralPath $log -SimpleMatch 'finalized MP4.' -Quiet)) {
            throw "The media self-test did not finish for $Executable"
        }
        if (-not (Select-String -LiteralPath $log -SimpleMatch 'Cast self-test passed. Phone, listener and listing closed.' -Quiet)) {
            throw "The Cast self-test did not finish for $Executable"
        }
        Write-Host "Self-test and cleanup passed for $Executable"
    }
    finally {
        $process.Dispose()
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log | ForEach-Object { Write-Host $_ } }
    }
}

$moved = @{}
try {
    # setup-msys2 uses RUNNER_TEMP. Hosted Windows images can also include C:\msys64.
    if ($env:GITHUB_ACTIONS -eq 'true') {
        foreach ($msys in (Join-Path $env:RUNNER_TEMP 'msys64'), "$env:SystemDrive\msys64") {
            if (Test-Path -LiteralPath $msys) {
                $aside = "msys64-aside-$([guid]::NewGuid().ToString('N'))"
                Rename-Item -LiteralPath $msys -NewName $aside
                $moved[$msys] = Join-Path (Split-Path -Parent $msys) $aside
            }
        }
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $temp)
    $app = Join-Path $temp 'MirrorWall Lite'
    Test-LiteDistribution (Join-Path $app 'MirrorWallLite.exe') $app $false
    Test-LiteDistribution $single (Join-Path $root 'app') $true
}
finally {
    foreach ($msys in $moved.Keys) { Rename-Item -LiteralPath $moved[$msys] -NewName 'msys64' }
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
