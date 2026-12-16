# Run with pwsh on Windows x64 with the .NET 10 SDK and Visual Studio C++ build tools.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][Alias('ReceiverPath', 'ReceiverFolder')][string]$Receiver,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$InformationalVersion
)
$ErrorActionPreference = 'Stop'
$windows = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $windows
$dist = Join-Path $windows 'dist'
$receiverDir = (Get-Item -LiteralPath $Receiver).FullName
foreach ($file in 'uxplay.exe', 'gst-plugin-scanner.exe', 'lib\gstreamer-1.0', 'avcodec-63.dll', 'avformat-63.dll',
    'avutil-61.dll', 'swscale-10.dll', 'UxPlay-LICENSE.txt', 'licenses\packages.txt', 'licenses\FFmpeg-LGPL-2.1.txt', 'licenses\uxplay-rtp.patch') {
    if (-not (Test-Path -LiteralPath (Join-Path $receiverDir $file))) { throw "Missing receiver file $file" }
}

$zip = Join-Path $dist 'MirrorWallLite-Windows.zip'
$exe = Join-Path $dist 'MirrorWallLite.exe'
$work = Join-Path $dist ("lite-" + [guid]::NewGuid().ToString('N'))
$app = Join-Path $work 'MirrorWall Lite'
$launcher = Join-Path $work 'launcher'
$common = @(
    '-c', 'Release',
    "-p:Version=$Version", "-p:InformationalVersion=$InformationalVersion",
    '-p:IncludeSourceRevisionInInformationalVersion=false', '-p:DebugSymbols=false', '-p:DebugType=None'
)
try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    dotnet publish (Join-Path $windows 'MirrorWallLite') @common -o $app
    if ($LASTEXITCODE -ne 0) { throw 'Publishing Mirror Wall Lite failed' }
    foreach ($file in 'MirrorWallLite.exe', 'MirrorWallLite.exe.config', 'FFmpeg.AutoGen-LICENSE.txt') {
        if (-not (Test-Path -LiteralPath (Join-Path $app $file))) { throw "Missing viewer file $file" }
    }
    $sdkRoot = Split-Path -Parent (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    Copy-Item -LiteralPath (Join-Path $sdkRoot 'LICENSE.txt') -Destination (Join-Path $app 'dotnet-LICENSE.txt')
    Copy-Item -LiteralPath $receiverDir -Destination (Join-Path $app 'receiver') -Recurse
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $app 'LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $repo 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $app 'Licenses and Source Code.txt')
    Get-ChildItem -LiteralPath $app -Recurse -File -Filter '*.pdb' | Remove-Item -Force
    $files = Get-ChildItem -LiteralPath $app -Recurse -File -Force
    $unpacked = ($files | Measure-Object Length -Sum).Sum
    Write-Host ('Unpacked  {0:N2} MiB. Largest 25 files' -f ($unpacked / 1MB))
    $files | Sort-Object Length -Descending | Select-Object -First 25 | ForEach-Object {
        Write-Host ('{0,8:N2} MiB  {1}' -f ($_.Length / 1MB), [IO.Path]::GetRelativePath($app, $_.FullName))
    }

    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [System.IO.Compression.CompressionLevel]::SmallestSize, $true)
    dotnet publish (Join-Path $windows 'MirrorWallLiteLauncher') @common -r win-x64 --self-contained true "-p:AppZip=$zip" -o $launcher
    if ($LASTEXITCODE -ne 0) { throw 'Publishing the NativeAOT launcher failed' }
    Copy-Item -LiteralPath (Join-Path $launcher 'MirrorWallLite.exe') -Destination $exe -Force
    $oversized = @()
    foreach ($artifact in $zip, $exe) {
        $item = Get-Item -LiteralPath $artifact
        Write-Host ('{0}  {1:N2} MiB' -f $item.Name, ($item.Length / 1MB))
        if ($item.Length -gt 60MB) { $oversized += $item.Name }
    }
    if ($oversized.Count) { throw "Over the 60 MiB download limit: $($oversized -join ', ')" }
}
finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
