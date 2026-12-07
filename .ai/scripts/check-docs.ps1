#requires -Version 5.1
<#
.SYNOPSIS
    Validates the project knowledge base under .ai/ and the links in AGENTS.md/README.md.

.DESCRIPTION
    Checks:
      - every .ai/**/*.md (except .ai/README.md) has front matter with status, updated and read-when;
      - status is one of the allowed values and updated is a real, non-future date;
      - every .ai doc is listed in .ai/README.md;
      - local Markdown links resolve in .ai docs and in the top-level docs.

    .ai/probe/ and .ai/verify/ are local harness scratch space and are skipped.

    Exit code 0 = clean, 1 = issues found.
#>

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$aiRoot = Join-Path $repoRoot '.ai'
$indexPath = Join-Path $aiRoot 'README.md'

$allowedStatus = @('active', 'guide', 'proposal', 'in-progress', 'implemented', 'reference', 'superseded')
$issues = New-Object System.Collections.Generic.List[string]
$today = Get-Date

function Add-Issue([string]$message)
{
    $issues.Add($message)
}

function Get-FrontMatter([string]$path)
{
    $text = [System.IO.File]::ReadAllText($path)
    $match = [regex]::Match($text, '\A---\r?\n(?<body>.*?)\r?\n---\r?\n', [System.Text.RegularExpressions.RegexOptions]::Singleline)
    if (-not $match.Success) { return $null }

    $meta = @{}
    foreach ($line in ($match.Groups['body'].Value -split '\r?\n'))
    {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $parts = $line.Split(':', 2)
        if ($parts.Count -eq 2)
        {
            $key = $parts[0].Trim()
            $value = $parts[1].Trim().Trim('"').Trim("'")
            $meta[$key] = $value
        }
    }
    return $meta
}

function Test-LinkTarget([string]$docPath, [string]$rawTarget)
{
    if ([string]::IsNullOrWhiteSpace($rawTarget)) { return }
    $target = $rawTarget.Trim().Trim('<').Trim('>')
    if ($target -match '^(https?:|mailto:|tel:|data:|#)') { return }
    if ($target.StartsWith('//')) { return }

    $target = ($target -split '\s+')[0]
    $target = ($target -split '#')[0]
    if ([string]::IsNullOrWhiteSpace($target)) { return }

    try { $target = [System.Uri]::UnescapeDataString($target) } catch { }

    $baseDir = Split-Path -Parent $docPath
    $resolved = Join-Path $baseDir $target
    if (-not (Test-Path -LiteralPath $resolved))
    {
        Add-Issue "$($docPath.Substring($repoRoot.Length + 1)): broken link '$rawTarget'"
    }
}

# Harness scratch space is not part of the knowledge base.
$excludedSegments = @('probe', 'verify')

$docFiles = @(Get-ChildItem -LiteralPath $aiRoot -Recurse -File -Filter '*.md' |
    Where-Object {
        if ($_.FullName -eq $indexPath) { return $false }
        $rel = $_.FullName.Substring($aiRoot.Length + 1)
        $segments = $rel -split '[\\/]'
        return -not ($segments | Where-Object { $excludedSegments -contains $_ })
    })

$indexText = if (Test-Path -LiteralPath $indexPath) { [System.IO.File]::ReadAllText($indexPath) } else { '' }

foreach ($file in $docFiles)
{
    $rel = $file.FullName.Substring($aiRoot.Length + 1).Replace('\', '/')
    $meta = Get-FrontMatter $file.FullName

    if ($null -eq $meta)
    {
        Add-Issue ".ai/${rel}: missing front matter (--- status/updated/read-when ---)"
    }
    else
    {
        foreach ($required in @('status', 'updated', 'read-when'))
        {
            if (-not $meta.ContainsKey($required) -or [string]::IsNullOrWhiteSpace($meta[$required]))
            {
                Add-Issue ".ai/${rel}: missing '$required' in front matter"
            }
        }

        if ($meta.ContainsKey('status') -and $allowedStatus -notcontains $meta['status'])
        {
            Add-Issue ".ai/${rel}: invalid status '$($meta['status'])' (allowed: $($allowedStatus -join ', '))"
        }

        if ($meta.ContainsKey('updated'))
        {
            $date = [datetime]::MinValue
            if (-not [datetime]::TryParseExact($meta['updated'], 'yyyy-MM-dd', [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::None, [ref]$date))
            {
                Add-Issue ".ai/${rel}: updated must be yyyy-MM-dd (got '$($meta['updated'])')"
            }
            elseif ($date.Date -gt $today.Date)
            {
                Add-Issue ".ai/${rel}: updated '$($meta['updated'])' is in the future"
            }
        }
    }

    if ($indexText.Length -gt 0 -and -not $indexText.Contains("($rel)"))
    {
        Add-Issue ".ai/${rel}: not listed in .ai/README.md"
    }
}

# Check links in the knowledge base and the entry-point docs.
$linkFiles = New-Object System.Collections.Generic.List[string]
foreach ($file in @(Get-ChildItem -LiteralPath $aiRoot -Recurse -File -Filter '*.md')) { $linkFiles.Add($file.FullName) }
foreach ($entry in @('AGENTS.md', 'README.md', 'CLAUDE.md')) { $linkFiles.Add((Join-Path $repoRoot $entry)) }
foreach ($folder in @('docs', '.opencode')) {
    $path = Join-Path $repoRoot $folder
    if (Test-Path -LiteralPath $path) {
        foreach ($file in @(Get-ChildItem -LiteralPath $path -Recurse -File -Filter '*.md')) { $linkFiles.Add($file.FullName) }
    }
}

foreach ($path in ($linkFiles | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Unique))
{
    $text = [System.IO.File]::ReadAllText($path)
    foreach ($match in [regex]::Matches($text, '\[[^\]]*\]\(([^)]+)\)'))
    {
        Test-LinkTarget $path $match.Groups[1].Value
    }
}

if ($issues.Count -eq 0)
{
    Write-Host "Docs check passed: $($docFiles.Count) docs, front matter, index and links are valid."
    exit 0
}

Write-Host "Docs check failed with $($issues.Count) issue(s):" -ForegroundColor Red
$issues | Sort-Object -Unique | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
exit 1
