[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $FfmpegDirectory,
    [ValidatePattern('^[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,5}$')]
    [string] $Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'
$msiVersion = [version] $Version
if ($msiVersion.Major -gt 255 -or $msiVersion.Minor -gt 255 -or $msiVersion.Build -gt 65535) {
    throw 'MSI version must fit major.minor.build (255.255.65535 maximum).'
}

$installerProject = Join-Path $PSScriptRoot 'installer/installer.wixproj'
$outputDirectory = Join-Path $PSScriptRoot 'bin/installer'
$stagingDirectory = Join-Path $PSScriptRoot "obj/installer/$([guid]::NewGuid())"
$publishDirectory = Join-Path $stagingDirectory 'publish'

try {
    & (Join-Path $PSScriptRoot 'publish.ps1') -FfmpegDirectory $FfmpegDirectory -Runtime win-x64 -OutputDirectory $publishDirectory -SelfContained
    & dotnet build $installerProject -c Release "-p:PublishDir=$publishDirectory" "-p:AppVersion=$msiVersion"
    if ($LASTEXITCODE -ne 0) { throw "WiX build failed ($LASTEXITCODE)." }
    $installer = Join-Path $outputDirectory "maimai-timing-align-$msiVersion-x64.msi"
    if (!(Test-Path -LiteralPath $installer -PathType Leaf)) { throw "WiX installer was not found: $installer" }
    Write-Host "Installer: $installer"
} finally {
    if (Test-Path -LiteralPath $stagingDirectory) {
        Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
    }
}
