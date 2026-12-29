<#
.SYNOPSIS
Extract and validate user-facing GitHub Release notes from windows/docs/release-notes.md.
#>
param(
    [string]$Version = '',
    [string]$NotesFile = '',
    [string]$PropsFile = '',
    [string]$OutFile = '',
    [switch]$Check,
    [switch]$AllowMissing,
    [switch]$SelfTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $NotesFile) { $NotesFile = Join-Path $Root 'docs/release-notes.md' }
if (-not $PropsFile) { $PropsFile = Join-Path $Root 'Directory.Build.props' }

function Read-AppVersion([string]$Path) {
    if (-not (Test-Path $Path)) { return '' }
    $raw = Get-Content -Raw -Encoding utf8 $Path
    if ($raw -match '<Version>\s*([^<\s]+)\s*</Version>') {
        return $Matches[1].Trim()
    }
    return ''
}

function Normalize-Version([string]$Raw) {
    $v = $Raw.Trim()
    $v = $v -replace '^windows-', ''
    $v = $v -replace '^[vV]', ''
    return $v
}

function Extract-Section([string]$FilePath, [string]$TargetVersion) {
    $lines = Get-Content -Encoding utf8 $FilePath
    $found = $false
    $collected = [System.Collections.Generic.List[string]]::new()
    foreach ($line in $lines) {
        $trimmed = $line.Trim()
        if ($trimmed -match '^##\s+(.+)$') {
            $heading = ($Matches[1].Trim()) -replace '^[vV]', ''
            if ($found) { break }
            if ($heading -eq $TargetVersion) {
                $found = $true
                continue
            }
        }
        if ($found) {
            $collected.Add($line)
        }
    }
    if (-not $found) { return $null }

    $start = 0
    while ($start -lt $collected.Count -and [string]::IsNullOrWhiteSpace($collected[$start])) { $start++ }
    $end = $collected.Count - 1
    while ($end -ge $start -and [string]::IsNullOrWhiteSpace($collected[$end])) { $end-- }
    if ($start -gt $end) { return '' }
    return ($collected.GetRange($start, $end - $start + 1) -join "`n")
}

function Compose-Body([string]$FilePath, [string]$TargetVersion, [bool]$AllowMissingFlag) {
    if (-not (Test-Path $FilePath)) {
        if ($AllowMissingFlag) { return '' }
        throw "missing release notes file: $FilePath"
    }

    $body = Extract-Section -FilePath $FilePath -TargetVersion $TargetVersion
    if ($null -eq $body) {
        if ($AllowMissingFlag) { return '' }
        throw "windows/docs/release-notes.md 缺少 ## $TargetVersion 章节。发版前请写面向用户的更新说明（简介 + 要点列表），不要使用 GitHub 自动 changelog。"
    }
    if ([string]::IsNullOrWhiteSpace($body)) {
        throw "## $TargetVersion 章节为空。"
    }
    if ($body -match '(?im)(Full Changelog|What.?s Changed|^## Changelog)') {
        throw "## $TargetVersion 看起来是 changelog，而不是面向用户的更新说明。"
    }

    $lines = $body -split "`n"
    $hasIntro = $false
    $hasBullet = $false
    foreach ($line in $lines) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        if ($line -match '^\s*[-*]\s+\S') {
            $hasBullet = $true
        } else {
            $hasIntro = $true
        }
    }
    if (-not $hasIntro) {
        throw "## $TargetVersion 需要一句简介，不要只列要点。"
    }
    if (-not $hasBullet) {
        throw "## $TargetVersion 需要至少一条以 - 开头的要点。"
    }
    return $body
}

function Invoke-SelfTest {
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("vela-win-notes-" + [System.Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
    try {
        $sample = Join-Path $tempDir 'release-notes.md'
        @"
# 更新说明

## 1.0.1

修复播放器稳定性。

- 优化原盘拆包播放

## 1.0.0

Vela Windows 首个正式版本。

- 支持 mpv 与系统双内核
"@ | Set-Content -Encoding utf8 $sample

        $body = Compose-Body -FilePath $sample -TargetVersion '1.0.1' -AllowMissingFlag $false
        if ($body -notmatch '修复播放器稳定性。' -or $body -notmatch '- 优化原盘拆包播放' -or $body -match '首个正式版本') {
            throw 'self-test failed: 1.0.1 extraction'
        }

        $missingFailed = $false
        try { Compose-Body -FilePath $sample -TargetVersion '9.9.9' -AllowMissingFlag $false | Out-Null } catch { $missingFailed = $true }
        if (-not $missingFailed) { throw 'self-test failed: missing version should throw' }

        $allowEmpty = Compose-Body -FilePath $sample -TargetVersion '9.9.9' -AllowMissingFlag $true
        if ($allowEmpty -ne '') { throw 'self-test failed: allow-missing should return empty' }

        $changelogSample = Join-Path $tempDir 'changelog.md'
        @"
## 2.0.0

Full Changelog: windows-v1.0.0...windows-v2.0.0
"@ | Set-Content -Encoding utf8 $changelogSample
        $changelogFailed = $false
        try { Compose-Body -FilePath $changelogSample -TargetVersion '2.0.0' -AllowMissingFlag $false | Out-Null } catch { $changelogFailed = $true }
        if (-not $changelogFailed) { throw 'self-test failed: changelog body should throw' }

        $realVersion = Read-AppVersion -Path $PropsFile
        if (-not $realVersion) { throw 'self-test failed: read Directory.Build.props Version' }
        Compose-Body -FilePath $NotesFile -TargetVersion $realVersion -AllowMissingFlag $false | Out-Null
        Write-Output 'self-test ok'
    } finally {
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $tempDir
    }
}

if ($SelfTest) {
    Invoke-SelfTest
    exit 0
}

if (-not $Version) {
    $Version = Read-AppVersion -Path $PropsFile
}
$Version = Normalize-Version -Raw $Version
if (-not $Version) {
    throw 'could not determine Windows version'
}

$Body = Compose-Body -FilePath $NotesFile -TargetVersion $Version -AllowMissingFlag $AllowMissing.IsPresent

if ($Check) {
    Write-Output "ok Vela Windows v$Version"
    exit 0
}

if ($OutFile) {
    $content = if ($Body) { "$Body`n" } else { '' }
    [System.IO.File]::WriteAllText($OutFile, $content, [System.Text.UTF8Encoding]::new($false))
}

if ($Body) {
    Write-Output $Body
}
