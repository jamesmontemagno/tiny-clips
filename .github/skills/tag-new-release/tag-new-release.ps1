[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("mac", "windows", "agent")]
    [string]$Platform,

    [Parameter(Mandatory = $false)]
    [string]$Version,

    [Parameter(Mandatory = $false)]
    [switch]$DryRun,

    [Parameter(Mandatory = $false)]
    [switch]$AllowEmpty
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Get-RepoRoot {
    $scriptDir = Split-Path -Parent $PSCommandPath
    return (Resolve-Path (Join-Path $scriptDir "..\..\..")).Path
}

function Get-PlistValue {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,
        [Parameter(Mandatory = $true)]
        [string]$KeyName
    )

    $plist = New-Object System.Xml.XmlDocument
    $plist.XmlResolver = $null
    $plist.LoadXml([System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8))
    $dict = $plist.SelectSingleNode("/plist/dict")
    if (-not $dict) {
        throw "Could not parse plist dict in $Path"
    }

    $nodes = @($dict.ChildNodes | Where-Object { $_.NodeType -eq [System.Xml.XmlNodeType]::Element })
    for ($i = 0; $i -lt $nodes.Count - 1; $i++) {
        if ($nodes[$i].Name -eq "key" -and $nodes[$i].InnerText -eq $KeyName) {
            return $nodes[$i + 1].InnerText
        }
    }

    throw "Could not find key '$KeyName' in $Path"
}

function Assert-CleanWorkingTree {
    $status = (git status --porcelain)
    if ($status) {
        throw "Working tree must be clean before tagging."
    }
}

function Get-ReleaseHeading {
    param(
        [string]$PlatformName,
        [string]$TagVersion,
        [string]$DateString
    )

    if ($PlatformName -eq "mac") {
        return "## $TagVersion - $DateString"
    }
    if ($PlatformName -eq "agent") {
        $packageVersion = $TagVersion -replace '^agent-v', ''
        return "## $packageVersion - $DateString"
    }

    return "## [$TagVersion] - $DateString"
}

function Build-TagMessage {
    param(
        [string[]]$Lines,
        [string]$ReleaseHeading,
        [string]$TagVersion,
        [switch]$AllowEmpty
    )

    $capture = $false
    $body = New-Object System.Collections.Generic.List[string]

    foreach ($line in $Lines) {
        if (-not $capture) {
            if ($line -eq $ReleaseHeading) {
                $capture = $true
            }
            continue
        }

        if ($line -match '^## ') {
            break
        }

        if ($line -match '^###\s+') {
            $body.Add(($line -replace '^###\s+', '') + ":")
        } else {
            $body.Add($line)
        }
    }

    if (-not ($body | Where-Object { $_ -match '^\-\s+' })) {
        if (-not $AllowEmpty) {
            throw "Unreleased contains no release notes. Add bullet points before preparing $TagVersion."
        }
        return "Release $TagVersion`n`nMaintenance release."
    }

    $messageLines = New-Object System.Collections.Generic.List[string]
    $messageLines.Add("Release $TagVersion")
    $messageLines.Add("")
    $messageLines.AddRange($body)
    return ($messageLines -join "`n")
}

function Test-ReleaseHasNotes {
    param(
        [string[]]$Lines,
        [string]$ReleaseHeading
    )

    $capture = $false
    foreach ($line in $Lines) {
        if (-not $capture) {
            if ($line -eq $ReleaseHeading) {
                $capture = $true
            }
            continue
        }
        if ($line -match '^## ') {
            break
        }
        if ($line -match '^\-\s+') {
            return $true
        }
    }

    return $false
}

$repoRoot = Get-RepoRoot
Set-Location $repoRoot

Assert-CleanWorkingTree

$today = Get-Date -Format "yyyy-MM-dd"

if ($Platform -eq "mac") {
    $changelogPath = Join-Path $repoRoot "CHANGELOG.md"
    $unreleasedLine = "## Unreleased"
    $infoPlistPath = Join-Path $repoRoot "mac\TinyClips\Info.plist"
    $appVersion = Get-PlistValue -Path $infoPlistPath -KeyName "CFBundleShortVersionString"
    $userProvidedVersion = $PSBoundParameters.ContainsKey('Version')

    if (-not $Version) {
        if ($appVersion -match '^[0-9]+\.[0-9]+$') {
            $Version = "v$appVersion.0-mac"
        } elseif ($appVersion -match '^[0-9]+\.[0-9]+\.[0-9]+$') {
            $Version = "v$appVersion-mac"
        } else {
            throw "mac app version must be X.Y or X.Y.Z in Info.plist, got: $appVersion"
        }
    }

    if ($Version -notmatch '^v[0-9]+(\.[0-9]+){2,3}(-mac)?$') {
        throw "Invalid mac version format: $Version (expected vX.Y.Z[-mac], vX.Y.Z.W[-mac])"
    }
    if ($Version -notmatch '-mac$') {
        $Version = "$Version-mac"
    }
    if (-not $userProvidedVersion) {
        if ($appVersion -match '^[0-9]+\.[0-9]+$') {
            $expectedVersion = "v$appVersion.0-mac"
        } elseif ($appVersion -match '^[0-9]+\.[0-9]+\.[0-9]+$') {
            $expectedVersion = "v$appVersion-mac"
        } else {
            throw "mac app version must be X.Y or X.Y.Z in Info.plist, got: $appVersion"
        }

        if ($Version -ne $expectedVersion) {
            throw "mac tag version ($Version) does not align with Info.plist version ($appVersion)."
        }
    }
} elseif ($Platform -eq "windows") {
    $changelogPath = Join-Path $repoRoot "windows\CHANGELOG.md"
    $unreleasedLine = "## [Unreleased]"

    if (-not $Version) {
        $latestWindowsTag = (git tag --list 'v*-windows' --sort=-creatordate | Select-Object -First 1)
        if (-not $latestWindowsTag) {
            throw "Could not infer a windows version. Provide -Version."
        }
        if ($latestWindowsTag -notmatch '^v([0-9]+)\.([0-9]+)\.([0-9]+)-windows$') {
            throw "Latest windows tag does not match expected pattern: $latestWindowsTag"
        }
        $Version = "v$($Matches[1]).$($Matches[2]).$([int]$Matches[3] + 1)-windows"
    }

    if ($Version -notmatch '^v[0-9]+\.[0-9]+\.[0-9]+-windows$') {
        throw "Invalid windows version format: $Version (expected vX.Y.Z-windows)"
    }
} else {
    $changelogPath = Join-Path $repoRoot "agent\CHANGELOG.md"
    $unreleasedLine = "## Unreleased"

    if (-not $Version) {
        $latestAgentTag = (git tag --list 'agent-v*' --sort=-creatordate | Select-Object -First 1)
        if (-not $latestAgentTag) {
            $Version = "agent-v0.1.0"
        } elseif ($latestAgentTag -cmatch '^agent-v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$') {
            $Version = "agent-v$($Matches[1]).$($Matches[2]).$([int]$Matches[3] + 1)"
        } else {
            throw "Latest Agent tag does not match expected pattern: $latestAgentTag"
        }
    }

    if ($Version -cnotmatch '^agent-v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$') {
        throw "Invalid Agent version format: $Version (expected agent-vX.Y.Z or agent-vX.Y.Z-preview.1)"
    }

    $agentVersion = $Version -replace '^agent-v', ''
    $projectXml = [xml](Get-Content -Raw (Join-Path $repoRoot "agent\src\TinyClips.Cli\TinyClips.Cli.csproj"))
    $projectVersion = @($projectXml.Project.PropertyGroup.PackageVersion | ForEach-Object { [string]$_ } | Where-Object { $_ })[0]
    $plugin = Get-Content -Raw (Join-Path $repoRoot "plugin.json") | ConvertFrom-Json
    $registry = Get-Content -Raw (Join-Path $repoRoot "agent\src\TinyClips.Cli\.mcp\server.json") | ConvertFrom-Json
    $registryPackageVersion = if ($registry.packages -and $registry.packages.Count -eq 1) { [string]$registry.packages[0].version } else { $null }
    $marketplace = Get-Content -Raw (Join-Path $repoRoot ".github\plugin\marketplace.json") | ConvertFrom-Json
    $entries = @($marketplace.plugins | Where-Object { $_.name -ceq "tinyclips" })
    $marketplaceEntry = if ($entries.Count -eq 1) { $entries[0] } else { $null }
    $source = if ($marketplaceEntry) { $marketplaceEntry.source } else { $null }
    $marketplaceIsPinned = $marketplaceEntry -and
        $marketplaceEntry.version -cmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -and
        $source.source -ceq "github" -and
        $source.repo -ceq "jamesmontemagno/tiny-clips" -and
        $source.path -ceq "." -and
        ($source.ref -ceq "main" -or $source.ref -ceq "agent-v$($marketplaceEntry.version)") -and
        $source.sha -cmatch '^[0-9a-f]{40}$'
    $mcp = Get-Content -Raw (Join-Path $repoRoot "mcp.json") | ConvertFrom-Json
    $server = $mcp.mcpServers.tinyclips
    $expectedArgs = @("dnx", "TinyClips@$agentVersion", "--verbosity", "quiet", "--yes", "--", "mcp")
    $launchVersion = if ($server.command -ceq "dotnet" -and
        (ConvertTo-Json -Compress -InputObject @($server.args)) -ceq (ConvertTo-Json -Compress -InputObject $expectedArgs)) { $agentVersion } else { $null }
    $metadata = [ordered]@{
        CLI = [string]$projectVersion
        plugin = [string]$plugin.version
        MCP = [string]$registry.version
        "MCP package" = $registryPackageVersion
        "MCP launch" = $launchVersion
    }
    $mismatches = @($metadata.GetEnumerator() | Where-Object { $_.Value -ne $agentVersion } |
        ForEach-Object { "$($_.Key)=$($_.Value)" })
    if (-not $marketplaceIsPinned) {
        $mismatches += "marketplace=(not pinned to a reviewed GitHub source and commit SHA)"
    }
    if ($mismatches.Count -gt 0) {
        throw "Tag version $agentVersion must match committed Agent metadata and the marketplace must remain pinned to a published-compatible source ($($mismatches -join ', ')). Run `node agent/scripts/bump-version.mjs <version>` and bump the Agent metadata first."
    }
}

if (git rev-parse -q --verify "refs/tags/$Version" 2>$null) {
    throw "Tag already exists: $Version"
}

if (-not (Test-Path $changelogPath)) {
    throw "Changelog not found: $changelogPath"
}

$originalLines = [System.IO.File]::ReadAllLines($changelogPath, [System.Text.Encoding]::UTF8)
$unreleasedIndex = [Array]::IndexOf($originalLines, $unreleasedLine)
if ($unreleasedIndex -lt 0) {
    throw "Could not find expected Unreleased heading in $changelogPath"
}

$releaseHeading = Get-ReleaseHeading -PlatformName $Platform -TagVersion $Version -DateString $today
$updatedLines = New-Object System.Collections.Generic.List[string]
for ($i = 0; $i -lt $originalLines.Count; $i++) {
    $updatedLines.Add($originalLines[$i])
    if ($i -eq $unreleasedIndex) {
        $updatedLines.Add("")
        $updatedLines.Add($releaseHeading)
    }
}

$hasReleaseNotes = Test-ReleaseHasNotes -Lines $updatedLines -ReleaseHeading $releaseHeading
$tagMessage = Build-TagMessage -Lines $updatedLines -ReleaseHeading $releaseHeading -TagVersion $Version -AllowEmpty:$AllowEmpty

if ($DryRun) {
    Write-Host "Dry run only; no commit or tag created."
    Write-Host "Platform: $Platform"
    Write-Host "Version: $Version"
    if ($hasReleaseNotes) {
        Write-Host "Changelog: $changelogPath"
    } else {
        Write-Host "Changelog: unchanged (no Unreleased notes)"
    }
    Write-Host ""
    Write-Host "Tag message preview:"
    Write-Host $tagMessage
    exit 0
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
if ($hasReleaseNotes) {
    [System.IO.File]::WriteAllText($changelogPath, ($updatedLines -join "`n"), $utf8NoBom)
    git add $changelogPath
    git commit -m @"
Mark $Version release

    Co-authored-by: copilot-swe-agent[bot] <198982749+Copilot@users.noreply.github.com>
"@
} else {
    git commit --allow-empty -m @"
Mark $Version release

    Co-authored-by: copilot-swe-agent[bot] <198982749+Copilot@users.noreply.github.com>
"@
}

$tagMessageFile = New-TemporaryFile
try {
    [System.IO.File]::WriteAllText($tagMessageFile, $tagMessage, $utf8NoBom)
    git tag -a $Version -F $tagMessageFile
} finally {
    Remove-Item -Force $tagMessageFile -ErrorAction SilentlyContinue
}

Write-Host "Created commit and tag: $Version"
Write-Host ""
git --no-pager show --no-patch --format=fuller $Version
Write-Host ""
Write-Host "Next steps:"
Write-Host "  git push origin main"
Write-Host "  git push origin $Version"
