param(
    [Parameter(Mandatory = $true)]
    [string]$Tag,
    [string]$ChangelogPath = "CHANGELOG.md",
    [string]$Repo = "",
    [string]$OutFile = ""
)

$ErrorActionPreference = "Stop"

$ver = $Tag.TrimStart('v', 'V')
$bodyLines = New-Object System.Collections.Generic.List[string]
$foundSection = $false

if (Test-Path -LiteralPath $ChangelogPath) {
    $lines = [System.IO.File]::ReadAllLines((Resolve-Path -LiteralPath $ChangelogPath).Path)
    $headerRegex = '^##\s+\[?v?' + [regex]::Escape($ver) + '\]?(?:\s|$)'
    $inSection = $false

    foreach ($line in $lines) {
        if (-not $inSection) {
            if ($line -match $headerRegex) {
                $inSection = $true
                $foundSection = $true
            }
            continue
        }

        if ($line -match '^##\s+' -or $line -match '^\[[^\]]+\]:\s+https?://') {
            break
        }

        $bodyLines.Add($line)
    }
}

# Resolve previous semver tag for Full Changelog link and fallback commit log
$prevErrPref = $ErrorActionPreference
$ErrorActionPreference = "Continue"
$allTags = @(git tag --list "v*" --sort=version:refname 2>$null | Where-Object { $_ -and $_.Trim().Length -gt 0 })
$prevTag = ""
$tagIndex = [Array]::IndexOf($allTags, $Tag)
if ($tagIndex -gt 0) {
    $prevTag = $allTags[$tagIndex - 1]
} elseif ($tagIndex -lt 0 -and $allTags.Count -gt 0) {
    $prevTag = $allTags[$allTags.Count - 1]
}

$body = ($bodyLines -join "`n").Trim()

if (-not $foundSection -or [string]::IsNullOrWhiteSpace($body)) {
    # Fallback: collect commit subjects since the previous tag
    git rev-parse --verify --quiet $Tag 2>$null | Out-Null
    $targetRef = if ($LASTEXITCODE -eq 0) { $Tag } else { "HEAD" }
    $range = if ($prevTag) { "$prevTag..$targetRef" } else { $targetRef }
    $commits = @(git log $range --no-merges --pretty=format:"- %s" 2>$null | Where-Object { $_ -and $_.Trim().Length -gt 0 })
    if ($commits.Count -gt 0) {
        $body = "### Changes`n" + ($commits -join "`n")
    } else {
        $body = "Release $Tag"
    }
}
$ErrorActionPreference = $prevErrPref

if (-not [string]::IsNullOrWhiteSpace($Repo) -and ($body -notmatch 'Full Changelog')) {
    if ($prevTag) {
        $body += "`n`n**Full Changelog**: https://github.com/$Repo/compare/$prevTag...$Tag"
    } else {
        $body += "`n`n**Full Changelog**: https://github.com/$Repo/commits/$Tag"
    }
}

$body = $body + "`n"

if (-not [string]::IsNullOrWhiteSpace($OutFile)) {
    $dir = Split-Path -Parent $OutFile
    if ($dir -and -not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($OutFile, $body, $utf8NoBom)
} else {
    Write-Output $body
}
