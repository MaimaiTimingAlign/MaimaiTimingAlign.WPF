[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $FfmpegDirectory,
    [ValidateNotNullOrEmpty()] [string] $DesktopRuntimeInstaller,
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
$bundleProject = Join-Path $PSScriptRoot 'installer/bundle/bundle.wixproj'
$setupUiProject = Join-Path $PSScriptRoot 'installer/SetupUI/SetupUI.csproj'
$outputDirectory = Join-Path $PSScriptRoot 'bin/installer'
$stagingDirectory = Join-Path $PSScriptRoot "obj/installer/$([guid]::NewGuid())"
$publishScript = Join-Path $PSScriptRoot 'publish.ps1'
$packageName = "maimai-timing-align-$msiVersion-x64"
$runtimeVersion = '9.0.23'
$runtimeHash = 'a68fe700452b90fb419d6fd7980453387a60d7dba53850a19d26d1c8b0999c031b918a7406689c91cec41ad797c7d2902d40c0f33aedfd52d40769d355b0a272'
$previousConsoleEncoding = [Console]::OutputEncoding
$previousDotnetLanguage = $env:DOTNET_CLI_UI_LANGUAGE

try {
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $env:DOTNET_CLI_UI_LANGUAGE = 'en-US'

    New-Item -ItemType Directory -Path $stagingDirectory -Force | Out-Null
    $runtimeFileName = "windowsdesktop-runtime-$runtimeVersion-win-x64.exe"
    $runtimePayload = Join-Path $stagingDirectory $runtimeFileName
    if ($DesktopRuntimeInstaller) {
        Copy-Item -LiteralPath $DesktopRuntimeInstaller -Destination $runtimePayload
    } else {
        $runtimeUrl = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$runtimeVersion/$runtimeFileName"
        Write-Host "Acquiring .NET Desktop Runtime $runtimeVersion for the offline bundle..."
        Invoke-WebRequest -Uri $runtimeUrl -OutFile $runtimePayload
    }
    if ((Get-FileHash -LiteralPath $runtimePayload -Algorithm SHA512).Hash -ne $runtimeHash) {
        throw "The SHA-512 checksum for $runtimeFileName does not match Microsoft's release metadata."
    }

    $publishDirectory = Join-Path $stagingDirectory 'publish'
    $msiOutput = Join-Path $stagingDirectory 'msi'
    $msiIntermediate = Join-Path $stagingDirectory 'msi-obj'
    $setupUiOutput = Join-Path $stagingDirectory 'setup-ui'
    $bundleOutput = Join-Path $stagingDirectory 'bundle'
    $bundleIntermediate = Join-Path $stagingDirectory 'bundle-obj'
    $publishOptions = @{ FfmpegDirectory = $FfmpegDirectory }
    if ($PSBoundParameters.ContainsKey('Version')) {
        $publishOptions.Version = $msiVersion.ToString()
    }
    & $publishScript -Runtime win-x64 -OutputDirectory $publishDirectory -SkipArchive @publishOptions

    Write-Host 'Building the application MSI...'
    & dotnet build $installerProject -c Release "-p:PublishDir=$publishDirectory" "-p:AppVersion=$msiVersion" `
        "-p:OutputPath=$msiOutput/" "-p:IntermediateOutputPath=$msiIntermediate/"
    if ($LASTEXITCODE -ne 0) { throw "WiX MSI build failed ($LASTEXITCODE)." }
    $appMsi = Join-Path $msiOutput "$packageName.msi"

    Write-Host 'Building the setup UI...'
    & dotnet publish $setupUiProject -c Release -o $setupUiOutput
    if ($LASTEXITCODE -ne 0) { throw "Setup UI build failed ($LASTEXITCODE)." }

    Write-Host 'Building the offline Burn setup...'
    & dotnet build $bundleProject -c Release "-p:AppVersion=$msiVersion" "-p:AppMsi=$appMsi" `
        "-p:BootstrapperDir=$setupUiOutput" "-p:DesktopRuntimeInstaller=$runtimePayload" `
        "-p:OutputPath=$bundleOutput/" "-p:IntermediateOutputPath=$bundleIntermediate/"
    if ($LASTEXITCODE -ne 0) { throw "WiX Burn build failed ($LASTEXITCODE)." }

    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
    $installer = Join-Path $bundleOutput "$packageName-setup.exe"
    Copy-Item -LiteralPath $installer -Destination $outputDirectory -Force
    $debugSymbols = [IO.Path]::ChangeExtension($installer, '.wixpdb')
    if (Test-Path -LiteralPath $debugSymbols -PathType Leaf) {
        Copy-Item -LiteralPath $debugSymbols -Destination $outputDirectory -Force
    }
    Write-Host "Installer: $(Join-Path $outputDirectory (Split-Path $installer -Leaf))"
} finally {
    [Console]::OutputEncoding = $previousConsoleEncoding
    $env:DOTNET_CLI_UI_LANGUAGE = $previousDotnetLanguage
    if (Test-Path -LiteralPath $stagingDirectory) {
        Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
    }
}
