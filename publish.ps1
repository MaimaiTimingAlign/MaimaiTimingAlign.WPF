[CmdletBinding(DefaultParameterSetName = 'Bundled')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Bundled')] [string] $FfmpegDirectory,
    [Parameter(Mandatory, ParameterSetName = 'External')] [switch] $SkipFfmpeg,
    [ValidateSet('win-x64', 'win-arm64')] [string] $Runtime = 'win-x64',
    [string] $OutputDirectory,
    [switch] $SelfContained,
    [switch] $SkipArchive,
    [ValidateNotNullOrEmpty()] [string] $Version
)

$ErrorActionPreference = 'Stop'
if (!$OutputDirectory) {
    $publishName = if ($SkipFfmpeg) { "$Runtime-no-ffmpeg" } else { $Runtime }
    $OutputDirectory = Join-Path $PSScriptRoot "bin/publish/$publishName"
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (!$SkipFfmpeg) {
    $distribution = (Resolve-Path -LiteralPath $FfmpegDirectory).Path
    $tools = if ((Test-Path -LiteralPath (Join-Path $distribution 'ffmpeg.exe') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $distribution 'ffprobe.exe') -PathType Leaf)) {
        $distribution
    } else {
        Join-Path $distribution 'bin'
    }
    foreach ($file in @((Join-Path $tools 'ffmpeg.exe'), (Join-Path $tools 'ffprobe.exe'), (Join-Path $distribution 'LICENSE'))) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing FFmpeg distribution file: $file" }
    }
}

$project = Join-Path $PSScriptRoot 'src/MaimaiTimingAlign.WPF/MaimaiTimingAlign.WPF.csproj'
$includeRuntime = $SelfContained.IsPresent.ToString().ToLowerInvariant()
$publishArguments = @($project, '-c', 'Release', '-r', $Runtime, '--self-contained', $includeRuntime, '-o', $OutputDirectory)
if ($PSBoundParameters.ContainsKey('Version')) {
    $publishArguments += "-p:Version=$Version"
}
dotnet publish @publishArguments
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

if (!$SkipFfmpeg) {
    $bundle = Join-Path $OutputDirectory 'ffmpeg'
    New-Item -ItemType Directory -Path $bundle -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $tools 'ffmpeg.exe'), (Join-Path $tools 'ffprobe.exe'), (Join-Path $distribution 'LICENSE') -Destination $bundle
    foreach ($notice in @('README.txt', 'COPYING.GPLv3', 'COPYING.LGPLv3')) {
        $file = Join-Path $distribution $notice
        if (Test-Path -LiteralPath $file -PathType Leaf) { Copy-Item -LiteralPath $file -Destination $bundle }
    }
    $version = & (Join-Path $tools 'ffmpeg.exe') -version
    if ($LASTEXITCODE -ne 0) { throw 'The supplied FFmpeg executable cannot run.' }
    @('FFmpeg version information:') + $version | Set-Content -LiteralPath (Join-Path $bundle 'SOURCE.txt') -Encoding utf8
}
Write-Host "Desktop distribution: $OutputDirectory"
if (!$SkipArchive) {
    $archive = "$OutputDirectory.zip"
    Compress-Archive -Path (Join-Path $OutputDirectory '*') -DestinationPath $archive -CompressionLevel Optimal -Force
    Write-Host "Desktop archive: $archive"
}
