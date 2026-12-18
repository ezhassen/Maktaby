<#
.SYNOPSIS
    Stamps the next winget-pkgs manifest from the newest committed one.

.DESCRIPTION
    winget manifests differ between versions in only a few values, so there is no
    reason to hand-maintain them: copy the newest committed manifest, rewrite
    those values, and validate the result. That keeps the submitted YAML
    byte-reviewable (it is a diff of a real, already-submitted manifest) and
    keeps CI free of any dependency on the winget-create module.

    The template is produced by wingetcreate and committed under
    winget/manifests/<first letter>/<Publisher>/<Package>/<version>/. It carries
    the two self-contained `-full` installers (x64 + arm64). Only the newest
    committed version is used, so bumping the app is enough — nothing in this
    file needs editing per release.

    Transformed per file:
      * every occurrence of the template version  -> the new version (this also
        covers InstallerUrl and ReleaseNotesUrl, which embed it)
      * x64 InstallerSha256                        -> the x64 hash
      * arm64 InstallerSha256                      -> the arm64 hash
      * ReleaseDate                                -> the release date
    Then normalised (LF, trailing newline) and re-validated, because winget-pkgs
    stores *.yaml with text=auto and its own tooling expects a clean file.

.PARAMETER Version
    PackageVersion to produce, without the leading "v", e.g. "1.0.41".

.PARAMETER X64Sha256
    SHA-256 of the published x64 `-setup-full.exe` asset. Case-insensitive;
    written upper-case to match the convention in winget-pkgs.

.PARAMETER Arm64Sha256
    SHA-256 of the published arm64 `-setup-full.exe` asset.

.PARAMETER ReleaseDate
    Release date as yyyy-MM-dd. Must parse as a real date - a typo here is the
    kind of thing the validator only catches on the submitted PR.

.PARAMETER TemplateVersion
    Version to copy. Defaults to the highest committed version, which is what you
    want for the normal "next release" case.

.PARAMETER OutDir
    Where to write the new manifest tree. Defaults to winget/out.

.EXAMPLE
    pwsh -File winget/new-manifest.ps1 -Version 1.0.41 -X64Sha256 883f... -Arm64Sha256 e975... -ReleaseDate 2026-12-16
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?$')]
    [string] $Version,

    [Parameter(Mandatory)] [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string] $X64Sha256,

    [Parameter(Mandatory)] [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string] $Arm64Sha256,

    [Parameter(Mandatory)]
    [datetime] $ReleaseDate,

    [string] $TemplateVersion,
    [string] $OutDir
)

$ErrorActionPreference = 'Stop'

$scriptRoot = $PSScriptRoot
$manifestRoot = Join-Path $scriptRoot 'manifests'
if (-not (Test-Path -LiteralPath $manifestRoot)) {
    throw "No manifests directory at $manifestRoot. Generate one with wingetcreate first."
}
if (-not $OutDir) { $OutDir = Join-Path $scriptRoot 'out' }

# --- 1. Pick the template --------------------------------------------------
$packageDir = Get-ChildItem -LiteralPath $manifestRoot -Directory -Recurse |
    Where-Object { $_.Name -eq 'Maktaby' } |
    Select-Object -First 1
if (-not $packageDir) { throw "No Maktaby package folder under $manifestRoot." }

# Keep the <letter>/<Publisher> prefix exactly as it is on disk - the first letter
# is lower-cased by winget-pkgs convention and the publisher folder keeps its
# casing, so rebuilding the path from scratch would eventually drift.
$relativePackage = $packageDir.FullName.Substring($manifestRoot.Length).TrimStart('\', '/')

$available = @(Get-ChildItem -LiteralPath $packageDir.FullName -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?$' } |
    Sort-Object { [version](($_.Name -split '-')[0]) })

if ($TemplateVersion) {
    $template = $available | Where-Object { $_.Name -eq $TemplateVersion }
    if (-not $template) {
        throw "Template version '$TemplateVersion' not found. Available: $($available.Name -join ', ')"
    }
} else {
    $template = $available | Select-Object -Last 1
    if ($available.Count -lt 1) { throw 'No committed manifest version to use as a template.' }
}

Write-Host "Template : $($template.FullName)  (v$($template.Name))"
Write-Host "Output   : $OutDir"

if ($template.Name -eq $Version) {
    throw "Version '$Version' is already committed under $($packageDir.FullName)."
}

# --- 2. Stamp --------------------------------------------------------------
$target = Join-Path (Join-Path $OutDir 'manifests') (Join-Path $relativePackage $Version)
New-Item -ItemType Directory -Path $target -Force | Out-Null

$shaX64 = $X64Sha256.ToUpperInvariant()
$shaArm64 = $Arm64Sha256.ToUpperInvariant()
$date = $ReleaseDate.ToString('yyyy-MM-dd')

$files = @(Get-ChildItem -LiteralPath $template.FullName -File -Filter '*.yaml')
if ($files.Count -lt 1) { throw "Template folder has no .yaml files: $($template.FullName)" }

foreach ($file in $files) {
    $text = [System.IO.File]::ReadAllText($file.FullName)

    # The version string appears in PackageVersion, InstallerUrl, ReleaseNotesUrl
    # and the header comment; one replacement covers all of them and nothing else.
    $text = $text.Replace($template.Name, $Version)

    # Stamp each architecture's own hash. The tempered lookahead stops the match at
    # the next "- Architecture:" entry, so x64 and arm64 stay independent.
    $text = [regex]::Replace($text,
        '(?s)(- Architecture: x64\b(?:(?!- Architecture:).)*?InstallerSha256:[ \t]*)[0-9A-Fa-f]{64}',
        '${1}' + $shaX64)
    $text = [regex]::Replace($text,
        '(?s)(- Architecture: arm64\b(?:(?!- Architecture:).)*?InstallerSha256:[ \t]*)[0-9A-Fa-f]{64}',
        '${1}' + $shaArm64)

    if ($text -match '(?m)^[ \t]*ReleaseDate:') {
        $text = [regex]::Replace($text, '(?m)^([ \t]*ReleaseDate:[ \t]*).*$', "`${1}$date")
    } elseif ($file.Name -like '*.installer.yaml') {
        # ReleaseDate is optional and wingetcreate omits it, but `winget show`
        # displays it - so add it rather than carrying a manifest without one.
        $text = $text.TrimEnd("`n") + "`nReleaseDate: $date`n"
    }

    $text = $text -replace "`r`n", "`n"
    if (-not $text.EndsWith("`n")) { $text += "`n" }

    $destination = Join-Path $target $file.Name
    [System.IO.File]::WriteAllText($destination, $text, [System.Text.UTF8Encoding]::new($false))
    Write-Host ("  {0,-40} -> {1}" -f $file.Name, $destination)
}

# --- 3. Re-validate the generated files ------------------------------------
$errors = @()

foreach ($file in Get-ChildItem -LiteralPath $target -File) {
    $text = [System.IO.File]::ReadAllText($file.FullName)

    $identifier = ([regex]::Match($text, '(?m)^PackageIdentifier:\s*(\S+)$')).Groups[1].Value
    if ($identifier -notmatch '^[A-Za-z0-9]+\.[A-Za-z0-9]+(\.[A-Za-z0-9]+)?$') {
        $errors += "$($file.Name): PackageIdentifier '$identifier' is not a valid <Publisher>.<PackageName>"
    }

    $version = ([regex]::Match($text, '(?m)^PackageVersion:\s*(\S+)$')).Groups[1].Value
    if ($version -ne $Version) {
        $errors += "$($file.Name): PackageVersion is '$version', expected '$Version'"
    }

    if ($text -match '\t') { $errors += "$($file.Name): contains a tab" }
    if ($text -match '(?m)[ \t]+$') { $errors += "$($file.Name): trailing whitespace" }
    if (-not $text.EndsWith("`n")) { $errors += "$($file.Name): no final newline" }
    if ($text -match [regex]::Escape($template.Name)) { $errors += "$($file.Name): still contains the template version string" }
}

$installerFile = Get-ChildItem -LiteralPath $target -Filter '*.installer.yaml' | Select-Object -First 1
if (-not $installerFile) {
    $errors += 'No *.installer.yaml produced - the manifest is not submittable.'
} else {
    $installerText = [System.IO.File]::ReadAllText($installerFile.FullName)
    if ($installerText -notmatch "(?s)- Architecture: x64\b(?:(?!- Architecture:).)*?InstallerSha256:[ \t]*$shaX64\b") { $errors += '*.installer.yaml: x64 InstallerSha256 was not stamped' }
    if ($installerText -notmatch "(?s)- Architecture: arm64\b(?:(?!- Architecture:).)*?InstallerSha256:[ \t]*$shaArm64\b") { $errors += '*.installer.yaml: arm64 InstallerSha256 was not stamped' }
    if ($installerText -notmatch "(?m)^[ \t]*ReleaseDate:[ \t]*$date[ \t]*$") { $errors += '*.installer.yaml: ReleaseDate was not stamped' }
    if ($installerText -notmatch [regex]::Escape($Version)) { $errors += '*.installer.yaml: InstallerUrl/ReleaseNotesUrl still reference the old version' }
    if ($installerText -match [regex]::Escape($template.Name)) { $errors += '*.installer.yaml: still contains the template version string' }
}

$localeFile = Get-ChildItem -LiteralPath $target -Filter '*.locale.en-US.yaml' | Select-Object -First 1
if (-not $localeFile) {
    $errors += 'No *.locale.en-US.yaml produced.'
} else {
    $localeText = [System.IO.File]::ReadAllText($localeFile.FullName)
    $short = ([regex]::Match($localeText, '(?m)^ShortDescription:\s*(.+)$')).Groups[1].Value.Trim()
    if ($short.Length -gt 80) { $errors += "locale: ShortDescription is $($short.Length) chars, the limit is 80" }
    if ($short.Length -eq 0) { $errors += 'locale: ShortDescription missing' }
    foreach ($tag in [regex]::Matches($localeText, '(?m)^- ([^\s:]+)$')) {
        if ($tag.Groups[1].Value -cmatch '[A-Z\s]') { $errors += "locale: tag '$($tag.Groups[1].Value)' must be lower-case with no spaces" }
    }
}

if ($errors.Count) {
    Write-Host ''
    Write-Host 'Generated manifest failed validation:' -ForegroundColor Red
    $errors | ForEach-Object { "  - $_" | Write-Host }
    exit 1
}

Write-Host ''
Write-Host "OK - manifest v$Version written and validated in $target"