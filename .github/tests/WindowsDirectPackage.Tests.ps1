[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $CurrentMsixPath,

    [Parameter(Mandatory)]
    [string] $HistoricalMsixPath
)

$ErrorActionPreference = 'Stop'
$validator = Join-Path $PSScriptRoot '..\..\windows\packaging\Assert-DirectPackage.ps1'
$current = (Resolve-Path -LiteralPath $CurrentMsixPath).Path
$historical = (Resolve-Path -LiteralPath $HistoricalMsixPath).Path
$releaseOptions = @{ ExpectedDotNetVersion = 'Auto'; RequireCurrentPayloads = $false }
$workDir = Join-Path ([IO.Path]::GetTempPath()) "tinyclips-package-tests-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $workDir | Out-Null
$fixture = Join-Path $workDir 'fixture.msix'

function Invoke-Check([string] $Name, [string] $Package, [hashtable] $Options = @{}, [string] $ExpectedError = '') {
    $failure = ''
    try { & $validator -MsixPath $Package -Architecture x64 @Options | Out-Null }
    catch { $failure = $_.Exception.Message }
    if ($ExpectedError) {
        if ($failure -notlike $ExpectedError) { throw "$Name expected '$ExpectedError', received '$failure'." }
    } elseif ($failure) {
        throw "$Name unexpectedly failed: $failure"
    }
    "PASS: $Name"
}

function Get-Entry($Archive, [string] $Name) {
    $entry = @($Archive.Entries | Where-Object Name -eq $Name)
    if ($entry.Count -ne 1) { throw "Expected one fixture entry '$Name', found $($entry.Count)." }
    return $entry[0]
}

function Edit-Fixture([scriptblock] $Edit) {
    Copy-Item -LiteralPath $current -Destination $fixture -Force
    $archive = [IO.Compression.ZipFile]::Open($fixture, [IO.Compression.ZipArchiveMode]::Update)
    try { & $Edit $archive } finally { $archive.Dispose() }
}

function Edit-RuntimeConfig($Archive, [scriptblock] $Edit) {
    $entry = Get-Entry $Archive 'TinyClips.App.runtimeconfig.json'
    $reader = [IO.StreamReader]::new($entry.Open())
    try { $json = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    & $Edit $json.runtimeOptions
    $name = $entry.FullName
    $entry.Delete()
    $writer = [IO.StreamWriter]::new($Archive.CreateEntry($name).Open())
    try { $writer.Write(($json | ConvertTo-Json -Depth 20)) } finally { $writer.Dispose() }
}

try {
    Invoke-Check 'Current package passes strict defaults' $current
    Invoke-Check 'Historical package passes inferred runtime and historical payloads' $historical $releaseOptions
    Invoke-Check 'Historical package accepts an explicit runtime expectation' $historical @{
        ExpectedDotNetVersion = '10.0'; RequireCurrentPayloads = $false
    }
    Invoke-Check 'Historical package is still rejected by current-build defaults' $historical @{} '*must target net11.0*'
    Invoke-Check 'Relaxing payload requirements does not relax the runtime pin' $historical @{
        RequireCurrentPayloads = $false
    } '*must target net11.0*'

    Edit-Fixture {
        param($archive)
        (Get-Entry $archive 'selfie_segmentation.onnx').Delete()
    }
    Invoke-Check 'Current package still requires the segmentation model' $fixture @{} '*missing the bundled Studio segmentation model*'
    Invoke-Check 'Historical payload mode permits absent later media assets' $fixture $releaseOptions

    Edit-Fixture {
        param($archive)
        Edit-RuntimeConfig $archive {
            param($options)
            $options.tfm = 'net10.0'
            ($options.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version = '10.0.0'
        }
    }
    Invoke-Check 'Auto runtime rejects a mismatched CoreCLR binary' $fixture $releaseOptions '*coreclr.dll is not .NET 10.0*'

    Edit-Fixture {
        param($archive)
        Edit-RuntimeConfig $archive {
            param($options)
            $options | Add-Member framework @{ name = 'Microsoft.NETCore.App'; version = '11.0.0' } -Force
        }
    }
    Invoke-Check 'Historical mode still rejects a framework-dependent configuration' $fixture $releaseOptions '*not machine-installed frameworks*'

    Edit-Fixture {
        param($archive)
        (Get-Entry $archive 'Microsoft.UI.Xaml.dll').Delete()
    }
    Invoke-Check 'Historical mode still requires WinUI' $fixture $releaseOptions "*missing required payload 'Microsoft.UI.Xaml.dll'*"

    Edit-Fixture {
        param($archive)
        $entry = Get-Entry $archive 'libSkiaSharp.dll'
        $buffer = [IO.MemoryStream]::new()
        $stream = $entry.Open()
        try { $stream.CopyTo($buffer); $bytes = $buffer.ToArray() }
        finally { $stream.Dispose(); $buffer.Dispose() }
        $header = [BitConverter]::ToInt32($bytes, 0x3c)
        $bytes[$header + 4] = 0x64
        $bytes[$header + 5] = 0xaa
        $name = $entry.FullName
        $entry.Delete()
        $stream = $archive.CreateEntry($name).Open()
        try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
    }
    Invoke-Check 'Historical mode validates Skia architecture when present' $fixture $releaseOptions "*libSkiaSharp.dll machine 'Arm64' does not match expected 'Amd64'*"
} finally {
    Remove-Item -LiteralPath $workDir -Recurse -Force
}
