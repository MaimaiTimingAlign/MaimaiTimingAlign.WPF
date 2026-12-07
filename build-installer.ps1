[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $FfmpegDirectory,
    [ValidateNotNullOrEmpty()] [string] $Version
)

$ErrorActionPreference = 'Stop'
if (!$PSBoundParameters.ContainsKey('Version')) {
    $project = Join-Path $PSScriptRoot 'src/MaimaiTimingAlign.WPF/MaimaiTimingAlign.WPF.csproj'
    $Version = & dotnet msbuild $project -nologo -p:Configuration=Release -getProperty:Version
    if ($LASTEXITCODE -ne 0) { throw "Reading the WPF project version failed ($LASTEXITCODE)." }
}
if ($Version -notmatch '\A[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,5}\z') {
    throw "Invalid MSI version '$Version'. Expected major.minor.build."
}
$msiVersion = [version] $Version
if ($msiVersion.Major -gt 255 -or $msiVersion.Minor -gt 255 -or $msiVersion.Build -gt 65535) {
    throw 'MSI version must fit major.minor.build (255.255.65535 maximum).'
}

$installerProject = Join-Path $PSScriptRoot 'installer/installer.wixproj'
$outputDirectory = Join-Path $PSScriptRoot 'bin/installer'
$stagingDirectory = Join-Path $PSScriptRoot "obj/installer/$([guid]::NewGuid())"
$publishScript = Join-Path $PSScriptRoot 'publish.ps1'
$packageName = "maimai-timing-align-$msiVersion-x64"
$variants = @(
    @{ Name = $packageName; PublishOptions = @{ FfmpegDirectory = $FfmpegDirectory; SelfContained = $true } }
    @{ Name = "$packageName-lite"; PublishOptions = @{ SkipFfmpeg = $true } }
)
$stagedInstallers = [System.Collections.Generic.List[System.IO.FileInfo]]::new()
$previousConsoleEncoding = [Console]::OutputEncoding
$previousDotnetLanguage = $env:DOTNET_CLI_UI_LANGUAGE

try {
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $env:DOTNET_CLI_UI_LANGUAGE = 'en-US'

    foreach ($variant in $variants) {
        $variantDirectory = Join-Path $stagingDirectory $variant.Name
        $publishDirectory = Join-Path $variantDirectory 'publish'
        $wixOutput = Join-Path $variantDirectory 'msi'
        $wixIntermediate = Join-Path $variantDirectory 'wix-obj'
        $publishOptions = $variant.PublishOptions

        Write-Host "Publishing $($variant.Name)..."
        if ($PSBoundParameters.ContainsKey('Version')) {
            $publishOptions.Version = $msiVersion.ToString()
        }
        & $publishScript -Runtime win-x64 -OutputDirectory $publishDirectory -SkipArchive @publishOptions

        Write-Host "Building $($variant.Name).msi..."
        & dotnet build $installerProject -c Release "-p:PublishDir=$publishDirectory" "-p:AppVersion=$msiVersion" `
            "-p:OutputName=$($variant.Name)" "-p:OutputPath=$wixOutput/" "-p:IntermediateOutputPath=$wixIntermediate/"
        if ($LASTEXITCODE -ne 0) { throw "WiX build failed for $($variant.Name) ($LASTEXITCODE)." }
        $installer = Join-Path $wixOutput "$($variant.Name).msi"
        if (!(Test-Path -LiteralPath $installer -PathType Leaf)) { throw "WiX installer was not found: $installer" }
        $stagedInstallers.Add((Get-Item -LiteralPath $installer))
    }

    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
    foreach ($installer in $stagedInstallers) {
        $destination = Join-Path $outputDirectory $installer.Name
        Copy-Item -LiteralPath $installer.FullName -Destination $destination -Force
        $debugSymbols = [IO.Path]::ChangeExtension($installer.FullName, '.wixpdb')
        if (Test-Path -LiteralPath $debugSymbols -PathType Leaf) {
            Copy-Item -LiteralPath $debugSymbols -Destination $outputDirectory -Force
        }
        Write-Host "Installer: $destination"
    }
} finally {
    [Console]::OutputEncoding = $previousConsoleEncoding
    $env:DOTNET_CLI_UI_LANGUAGE = $previousDotnetLanguage
    if (Test-Path -LiteralPath $stagingDirectory) {
        Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
    }
}
