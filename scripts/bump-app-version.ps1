#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [string]$Version,

    [ValidateSet('Both', 'Mac', 'Windows')]
    [string]$Platform = 'Both'
)

$ErrorActionPreference = 'Stop'

if ($Version -cnotmatch '\A[0-9]+\.[0-9]+(?:\.[0-9]+)?\z') {
    throw 'Specify a numeric version in X.Y.Z format (X.Y is also accepted for -Platform Mac).'
}

$targets = @()
if ($Platform -ne 'Windows') {
    $plistPattern = '(<key>CFBundleShortVersionString</key>\s*<string>)[0-9]+(?:\.[0-9]+)+(?=</string>)'
    $targets += @{ Path = 'mac/TinyClips/Info.plist'; Pattern = $plistPattern; Count = 1; Version = $Version }
    $targets += @{ Path = 'mac/TinyClips/Info-MAS.plist'; Pattern = $plistPattern; Count = 1; Version = $Version }
    $targets += @{
        Path = 'mac/TinyClips.xcodeproj/project.pbxproj'
        Pattern = '(?m)^([ \t]*MARKETING_VERSION[ \t]*=[ \t]*)[0-9]+(?:\.[0-9]+)+(?=;)'
        Count = 4
        Version = $Version
    }
}
if ($Platform -ne 'Mac') {
    $packageVersion = $null
    if (-not [version]::TryParse($Version, [ref]$packageVersion) -or
        $packageVersion.Major -lt 1 -or $packageVersion.Major -gt 65535 -or
        $packageVersion.Minor -gt 65535 -or
        $packageVersion.Build -lt 0 -or $packageVersion.Build -gt 65535) {
        throw 'Windows requires X.Y.Z with a major version from 1 to 65535 and minor and patch from 0 to 65535.'
    }

    $app = 'windows/src/TinyClips.App'
    $targets += @{ Path = "$app/TinyClips.App.csproj"; Pattern = '(<Version>)[0-9]+(?:\.[0-9]+){2}(?=</Version>)'; Count = 1; Version = $Version }
    $identityPattern = '(<Identity\b[^>]*?\sVersion=")[0-9]+(?:\.[0-9]+){3}(?=")'
    foreach ($manifest in 'Package.appxmanifest', 'Package.Store.appxmanifest') {
        $targets += @{ Path = "$app/$manifest"; Pattern = $identityPattern; Count = 1; Version = "$Version.0" }
    }
}

$root = Split-Path -Parent $PSScriptRoot
$utf8 = [Text.UTF8Encoding]::new($false, $true)

# Validate every edit before writing; replace only version values to preserve file formatting.
$edits = foreach ($target in $targets) {
    $path = Join-Path $root $target.Path
    $original = $utf8.GetString([IO.File]::ReadAllBytes($path))
    $pattern = [regex]::new($target.Pattern)
    $count = $pattern.Matches($original).Count
    if ($count -ne $target.Count) {
        throw "Expected $($target.Count) version field(s) in $($target.Path); found $count. No files were changed."
    }
    $updated = $pattern.Replace($original, '${1}' + $target.Version)
    if ($updated -cne $original) {
        @{ Path = $path; Content = $updated; DisplayPath = $target.Path }
    }
}

foreach ($edit in $edits) {
    [IO.File]::WriteAllText($edit.Path, $edit.Content, $utf8)
    Write-Output "Updated $($edit.DisplayPath)"
}
Write-Output "Tiny Clips app version: $Version ($Platform)"
