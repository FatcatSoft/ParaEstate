<#
.SYNOPSIS
    Validates ParaEstate repository metadata, version consistency, and localization files.
    Compatible with both Windows PowerShell 5.1 and PowerShell 7+ (Linux/macOS/Windows).
#>
[CmdletBinding()]
param(
    [string]$ExpectedTag = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$pluginPath = Join-Path $repoRoot "src/ParaEstate/Plugin.cs"
$csprojPath = Join-Path $repoRoot "src/ParaEstate/ParaEstate.csproj"
$locDir = Join-Path $repoRoot "src/ParaEstate/Localization"
$assetsDir = Join-Path $repoRoot "src/ParaEstate/Assets"
$licensePath = Join-Path $repoRoot "LICENSE"

$errors = New-Object System.Collections.Generic.List[string]
$warnings = New-Object System.Collections.Generic.List[string]

function Add-Err([string]$msg) {
    $errors.Add($msg)
    Write-Host "[ERROR] $msg" -ForegroundColor Red
}

function Add-Warn([string]$msg) {
    $warnings.Add($msg)
    Write-Host "[WARN]  $msg" -ForegroundColor Yellow
}

Write-Host "=== ParaEstate Repository Validation ===" -ForegroundColor Cyan

# 1. Check required files
foreach ($req in @($pluginPath, $csprojPath, $licensePath, (Join-Path $assetsDir "ParaEstate_icon.png"))) {
    if (-not (Test-Path $req)) {
        Add-Err "Missing required file: $req"
    }
}

# 2. Extract and compare version metadata
$pluginVersion = $null
$targetGameVersion = $null
$csprojVersion = $null

if (Test-Path $pluginPath) {
    $pluginText = Get-Content -Path $pluginPath -Raw -Encoding UTF8
    $mVer = [regex]::Match($pluginText, 'public\s+const\s+string\s+PluginVersion\s*=\s*"([^"]+)"\s*;')
    if ($mVer.Success) {
        $pluginVersion = $mVer.Groups[1].Value.Trim()
    } else {
        Add-Err "Could not find PluginVersion constant in src/ParaEstate/Plugin.cs"
    }

    $mGame = [regex]::Match($pluginText, 'public\s+const\s+string\s+TargetGameVersion\s*=\s*"([^"]+)"\s*;')
    if ($mGame.Success) {
        $targetGameVersion = $mGame.Groups[1].Value.Trim()
        if ($targetGameVersion -notmatch '^\d+\.\d+\.\d+[A-Za-z]?(?:\.\d+)?(?:-[A-Za-z0-9.\-]+)?$') {
            Add-Err "TargetGameVersion '$targetGameVersion' does not look like a valid version string."
        }
    } else {
        Add-Err "Could not find TargetGameVersion constant in src/ParaEstate/Plugin.cs"
    }
}

if (Test-Path $csprojPath) {
    [xml]$csprojXml = Get-Content -Path $csprojPath -Raw -Encoding UTF8
    $verNodes = $csprojXml.SelectNodes("//PropertyGroup/Version")
    if ($verNodes -and $verNodes.Count -gt 0) {
        $csprojVersion = $verNodes[0].InnerText.Trim()
    } else {
        Add-Err "Could not find <Version> element in src/ParaEstate/ParaEstate.csproj"
    }
}

if ($pluginVersion -and $csprojVersion) {
    if ($pluginVersion -ne $csprojVersion) {
        Add-Err "Version mismatch: Plugin.cs has '$pluginVersion' but ParaEstate.csproj has '$csprojVersion'."
    } else {
        Write-Host "[OK]    Version: $pluginVersion (TargetGameVersion: $targetGameVersion)" -ForegroundColor Green
    }
}

if (-not [string]::IsNullOrWhiteSpace($ExpectedTag) -and $pluginVersion) {
    $normalizedTag = $ExpectedTag.Trim() -replace '^v', ''
    if ($normalizedTag -ne $pluginVersion) {
        Add-Err "Git tag '$ExpectedTag' does not match PluginVersion '$pluginVersion'."
    } else {
        Write-Host "[OK]    Git tag '$ExpectedTag' matches PluginVersion." -ForegroundColor Green
    }
}

# 3. Validate localization JSON files and key parity
if (-not (Test-Path $locDir)) {
    Add-Err "Missing Localization directory: $locDir"
} else {
    $jsonFiles = Get-ChildItem -Path $locDir -Filter "*.json" -File | Sort-Object Name
    if ($jsonFiles.Count -eq 0) {
        Add-Err "No localization JSON files found in $locDir"
    }

    $parsedLocales = @{}
    foreach ($file in $jsonFiles) {
        try {
            $raw = Get-Content -Path $file.FullName -Raw -Encoding UTF8
            $obj = $raw | ConvertFrom-Json
            if ($null -eq $obj) {
                Add-Err "Localization file '$($file.Name)' parsed to null."
                continue
            }
            $keys = New-Object System.Collections.Generic.HashSet[string]
            foreach ($prop in $obj.PSObject.Properties) {
                [void]$keys.Add($prop.Name)
            }
            if ($keys.Count -eq 0) {
                Add-Err "Localization file '$($file.Name)' contains 0 keys."
            }
            $parsedLocales[$file.Name] = $keys
            Write-Host "[OK]    Parsed $($file.Name) ($($keys.Count) keys)" -ForegroundColor Green
        } catch {
            Add-Err "Invalid JSON in '$($file.Name)': $($_.Exception.Message)"
        }
    }

    if (-not $parsedLocales.ContainsKey("en.json")) {
        Add-Err "Baseline localization file 'en.json' is missing or invalid."
    } else {
        $baseKeys = $parsedLocales["en.json"]
        foreach ($name in ($parsedLocales.Keys | Sort-Object)) {
            if ($name -eq "en.json") { continue }
            $otherKeys = $parsedLocales[$name]

            $missing = New-Object System.Collections.Generic.List[string]
            foreach ($k in $baseKeys) {
                if (-not $otherKeys.Contains($k)) { $missing.Add($k) }
            }
            $extra = New-Object System.Collections.Generic.List[string]
            foreach ($k in $otherKeys) {
                if (-not $baseKeys.Contains($k)) { $extra.Add($k) }
            }

            if ($missing.Count -gt 0) {
                $sample = ($missing | Select-Object -First 10) -join ", "
                Add-Err "$name is missing $($missing.Count) key(s) present in en.json: $sample"
            }
            if ($extra.Count -gt 0) {
                $sample = ($extra | Select-Object -First 10) -join ", "
                Add-Warn "$name has $($extra.Count) extra key(s) not in en.json: $sample"
            }
            if ($missing.Count -eq 0 -and $extra.Count -eq 0) {
                Write-Host "[OK]    Key parity verified: $name matches en.json." -ForegroundColor Green
            }
        }
    }
}

Write-Host ""
if ($errors.Count -gt 0) {
    Write-Host "Validation FAILED with $($errors.Count) error(s) and $($warnings.Count) warning(s)." -ForegroundColor Red
    exit 1
}

Write-Host "Validation PASSED ($($warnings.Count) warning(s))." -ForegroundColor Green
exit 0
