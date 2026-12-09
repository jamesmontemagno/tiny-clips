[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $MsixPath,

    [Parameter(Mandatory)]
    [ValidateSet('x64', 'arm64')]
    [string] $Architecture,

    [ValidatePattern('^(Auto|[1-9]\d*\.\d+)$')]
    [string] $ExpectedDotNetVersion = '11.0',

    [bool] $RequireCurrentPayloads = $true
)

$ErrorActionPreference = 'Stop'
$resolvedMsix = (Resolve-Path $MsixPath).Path
$verifyDirectory = Join-Path ([IO.Path]::GetTempPath()) "tinyclips-package-$([Guid]::NewGuid().ToString('N'))"
$zipPath = "$resolvedMsix.zip"

function Get-PackageFile([string] $Name, [switch] $Optional) {
    $file = Get-ChildItem $verifyDirectory -Recurse -File |
        Where-Object { $_.Name -ieq $Name } |
        Select-Object -First 1
    if (-not $file -and -not $Optional) {
        throw "Direct package is missing required payload '$Name'."
    }

    return $file
}

try {
    Copy-Item $resolvedMsix $zipPath -Force
    Expand-Archive $zipPath -DestinationPath $verifyDirectory -Force

    [xml] $manifest = Get-Content (Join-Path $verifyDirectory 'AppxManifest.xml') -Raw
    $manifestArchitecture = [string] $manifest.Package.Identity.ProcessorArchitecture
    if ($manifestArchitecture -ine $Architecture) {
        throw "Package architecture '$manifestArchitecture' does not match expected '$Architecture'."
    }

    $frameworkDependencies = $manifest.SelectNodes("//*[local-name()='PackageDependency']")
    $windowsAppRuntimeDependency = $frameworkDependencies |
        Where-Object { $_.Name -like 'Microsoft.WindowsAppRuntime*' }
    if ($windowsAppRuntimeDependency) {
        throw "Direct package still declares a Windows App Runtime framework dependency."
    }

    # With an embedded App Installer declaration, Windows validates the package on first launch
    # and that first process crashes activating WinUI (CLASS_E_CLASSNOTAVAILABLE, exit code
    # 0xC0000409), which failed microsoft/winget-pkgs#442954. Auto-updating installs use the
    # standalone .appinstaller release asset instead.
    if ($manifest.SelectNodes("//*[local-name()='AutoUpdate']").Count -gt 0) {
        throw "Direct package declares uap13:AutoUpdate; the App Installer configuration must not be embedded."
    }
    if (Get-ChildItem $verifyDirectory -Recurse -File -Filter *.appinstaller | Select-Object -First 1) {
        throw "Direct package contains an embedded .appinstaller file."
    }

    $appRuntime = Get-PackageFile 'Microsoft.WindowsAppRuntime.dll'
    $xamlRuntime = Get-PackageFile 'Microsoft.UI.Xaml.dll'
    $appExecutable = Get-PackageFile 'TinyClips.App.exe'

    # Direct packages bundle the .NET runtime and run on CoreCLR, like the Store flavor. A missing
    # managed assembly or runtime means the package is NativeAOT or framework-dependent instead.
    $managedApp = Get-PackageFile 'TinyClips.App.dll'
    $coreClr = Get-PackageFile 'coreclr.dll'
    $null = Get-PackageFile 'hostfxr.dll'
    $null = Get-PackageFile 'hostpolicy.dll'

    $runtimeConfigFile = Get-PackageFile 'TinyClips.App.runtimeconfig.json'
    $runtimeOptions = (Get-Content $runtimeConfigFile.FullName -Raw | ConvertFrom-Json).runtimeOptions
    $dotNetVersion = $ExpectedDotNetVersion
    if ($dotNetVersion -eq 'Auto') {
        if ($runtimeOptions.tfm -notmatch '^net([1-9]\d*\.\d+)$') {
            throw "Direct package has an unsupported runtime target '$($runtimeOptions.tfm)'."
        }
        $dotNetVersion = $Matches[1]
    }
    if ($runtimeOptions.tfm -ne "net$dotNetVersion" -or $runtimeOptions.framework -or $runtimeOptions.frameworks) {
        throw "Direct package must target net$dotNetVersion with included frameworks, not machine-installed frameworks."
    }
    $includedCoreRuntime = @($runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' })
    $runtimePattern = '^' + [regex]::Escape($dotNetVersion) + '\.\d+$'
    if ($includedCoreRuntime.Count -ne 1 -or $includedCoreRuntime[0].version -notmatch $runtimePattern) {
        throw "Direct package must include a stable .NET $dotNetVersion Core runtime."
    }
    $coreClrVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($coreClr.FullName)
    $expectedVersion = [version] $dotNetVersion
    if ($coreClrVersion.ProductMajorPart -ne $expectedVersion.Major -or $coreClrVersion.ProductMinorPart -ne $expectedVersion.Minor) {
        throw "Bundled coreclr.dll is not .NET ${dotNetVersion}: '$($coreClrVersion.ProductVersion)'."
    }
    $skia = Get-PackageFile 'libSkiaSharp.dll' -Optional:(-not $RequireCurrentPayloads)
    if ($RequireCurrentPayloads -and -not (Test-Path -LiteralPath (Join-Path $appExecutable.DirectoryName 'Assets\Studio\selfie_segmentation.onnx') -PathType Leaf)) {
        throw "Direct package is missing the bundled Studio segmentation model."
    }

    # Whisper.net looks for its native libraries in runtimes/<rid> beside the app, and a package
    # without them still builds and runs until someone generates captions.
    $whisperRid = if ($Architecture -eq 'arm64') { 'win-arm64' } else { 'win-x64' }
    if ($RequireCurrentPayloads) {
        foreach ($name in @('whisper.dll', 'ggml-whisper.dll', 'ggml-base-whisper.dll', 'ggml-cpu-whisper.dll')) {
            $whisperLibrary = Join-Path $appExecutable.DirectoryName "runtimes/$whisperRid/$name"
            if (-not (Test-Path -LiteralPath $whisperLibrary)) {
                throw "Direct package is missing the speech recognition library 'runtimes/$whisperRid/$name'."
            }
        }
    }

    Add-Type -AssemblyName System.Reflection.Metadata
    $expectedMachine = if ($Architecture -eq 'arm64') { 'Arm64' } else { 'Amd64' }
    $nativeFiles = @($appExecutable, $coreClr)
    if ($skia) { $nativeFiles += $skia }
    foreach ($nativeFile in $nativeFiles) {
        $stream = [IO.File]::OpenRead($nativeFile.FullName)
        $peReader = $null
        try {
            $peReader = [System.Reflection.PortableExecutable.PEReader]::new($stream)
            $actualMachine = [string] $peReader.PEHeaders.CoffHeader.Machine
            if ($actualMachine -ne $expectedMachine) {
                throw "$($nativeFile.Name) machine '$actualMachine' does not match expected '$expectedMachine'."
            }
        }
        finally {
            if ($peReader) {
                $peReader.Dispose()
            }
            $stream.Dispose()
        }
    }

    $executableText = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($appExecutable.FullName))
    if ($executableText.IndexOf('activatableClass', [StringComparison]::OrdinalIgnoreCase) -lt 0) {
        throw "TinyClips.App.exe is missing embedded registration-free WinRT activatable-class metadata."
    }

    $msix = Get-Item $resolvedMsix
    $expandedBytes = (Get-ChildItem $verifyDirectory -Recurse -File | Measure-Object Length -Sum).Sum
    [pscustomobject]@{
        Architecture = $Architecture
        DotNetRuntime = $includedCoreRuntime[0].version
        MsixMiB = [Math]::Round($msix.Length / 1MB, 2)
        ExpandedMiB = [Math]::Round($expandedBytes / 1MB, 2)
        ManagedAppMiB = [Math]::Round($managedApp.Length / 1MB, 2)
        WindowsAppRuntimeMiB = [Math]::Round($appRuntime.Length / 1MB, 2)
        XamlRuntimeMiB = [Math]::Round($xamlRuntime.Length / 1MB, 2)
    } | Format-List
}
finally {
    Remove-Item $zipPath -Force -ErrorAction SilentlyContinue
    Remove-Item $verifyDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
