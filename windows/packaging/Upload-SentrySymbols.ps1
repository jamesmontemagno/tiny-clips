[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Project,
    [Parameter(Mandatory)]
    [string] $SymbolsPath
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($env:SENTRY_AUTH_TOKEN)) {
    throw 'Set SENTRY_AUTH_TOKEN in the release workflow.'
}

$symbols = @(Get-ChildItem -LiteralPath $SymbolsPath -Recurse -File -Filter '*.pdb')
if ($symbols.Count -eq 0) {
    throw "No PDBs found in '$SymbolsPath'."
}

$package = dotnet msbuild $Project -nologo -p:Platform=x64 -getProperty:PkgSentry
if ($LASTEXITCODE -ne 0 -or -not $package) {
    throw 'Could not locate the Sentry NuGet package.'
}
$cli = Join-Path $package 'tools/sentry-cli-Windows-x86_64.exe'
& $cli debug-files upload --org refractored-llc --project tiny-clips-windows --type portablepdb --wait $SymbolsPath
if ($LASTEXITCODE -ne 0) {
    throw 'Sentry PDB upload failed.'
}
