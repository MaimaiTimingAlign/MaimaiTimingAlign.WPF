[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $FfmpegDirectory,
    [Parameter(Mandatory)] [string] $FfmpegSourceUrl,
    [ValidateSet('win-x64', 'win-arm64')] [string] $Runtime = 'win-x64',
    [string] $OutputDirectory,
    [switch] $SelfContained
)

$ErrorActionPreference = 'Stop'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot "bin/publish/$Runtime" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$distribution = (Resolve-Path -LiteralPath $FfmpegDirectory).Path
$tools = Join-Path $distribution 'bin'
$sourceUri = [uri] $FfmpegSourceUrl
if (!$sourceUri.IsAbsoluteUri -or $sourceUri.Scheme -ne 'https') {
    throw 'FfmpegSourceUrl must point to the corresponding source for the distributed FFmpeg build.'
}
foreach ($file in @((Join-Path $tools 'ffmpeg.exe'), (Join-Path $tools 'ffprobe.exe'), (Join-Path $distribution 'LICENSE'))) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing FFmpeg distribution file: $file" }
}

$project = Join-Path $PSScriptRoot 'MaimaiTimingAlign.WPF.csproj'
$includeRuntime = $SelfContained.IsPresent.ToString().ToLowerInvariant()
dotnet publish $project -c Release -r $Runtime --self-contained $includeRuntime -o $OutputDirectory
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

$bundle = Join-Path $OutputDirectory 'ffmpeg'
New-Item -ItemType Directory -Path $bundle -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $tools 'ffmpeg.exe'), (Join-Path $tools 'ffprobe.exe'), (Join-Path $distribution 'LICENSE') -Destination $bundle
foreach ($notice in @('README.txt', 'COPYING.GPLv3', 'COPYING.LGPLv3')) {
    $file = Join-Path $distribution $notice
    if (Test-Path -LiteralPath $file -PathType Leaf) { Copy-Item -LiteralPath $file -Destination $bundle }
}
$version = & (Join-Path $tools 'ffmpeg.exe') -version
if ($LASTEXITCODE -ne 0) { throw 'The supplied FFmpeg executable cannot run.' }
@('FFmpeg corresponding source: ' + $sourceUri.AbsoluteUri) + $version | Set-Content -LiteralPath (Join-Path $bundle 'SOURCE.txt') -Encoding utf8
Write-Host "Desktop distribution: $OutputDirectory"
