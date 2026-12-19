<#
.SYNOPSIS
    Validates, builds (Release), and packages ParaEstate into a clean BepInEx distribution zip.
    Optionally publishes the release to GitHub Releases via the GitHub CLI (gh).

.EXAMPLE
    .\scripts\package_release.ps1
    Builds and creates dist\ParaEstate-v0.8.0.zip + SHA256 + RELEASE_NOTES.

.EXAMPLE
    .\scripts\package_release.ps1 -Publish -Draft
    Builds, packages, and uploads a Draft GitHub Release via gh CLI.
#>
[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [string]$OutputDir = "dist",
    [switch]$IncludePdb,
    [switch]$Publish,
    [switch]$Draft
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$validateScript = Join-Path $PSScriptRoot "validate_repo.ps1"
$pluginPath = Join-Path $repoRoot "src/ParaEstate/Plugin.cs"
$csprojPath = Join-Path $repoRoot "src/ParaEstate/ParaEstate.csproj"
$locDir = Join-Path $repoRoot "src/ParaEstate/Localization"
$assetsDir = Join-Path $repoRoot "src/ParaEstate/Assets"
$licensePath = Join-Path $repoRoot "LICENSE"
$readmePath = Join-Path $repoRoot "README.md"

# 1. Run shared validation
& $validateScript
if ($LASTEXITCODE -ne 0) {
    throw "Repository validation failed. Aborting package."
}

# 2. Extract metadata from Plugin.cs
$pluginText = Get-Content -Path $pluginPath -Raw -Encoding UTF8
$version = [regex]::Match($pluginText, 'public\s+const\s+string\s+PluginVersion\s*=\s*"([^"]+)"\s*;').Groups[1].Value.Trim()
$targetGame = [regex]::Match($pluginText, 'public\s+const\s+string\s+TargetGameVersion\s*=\s*"([^"]+)"\s*;').Groups[1].Value.Trim()
$ghOwner = [regex]::Match($pluginText, 'public\s+const\s+string\s+GitHubOwner\s*=\s*"([^"]+)"\s*;').Groups[1].Value.Trim()
$ghRepo = [regex]::Match($pluginText, 'public\s+const\s+string\s+GitHubRepo\s*=\s*"([^"]+)"\s*;').Groups[1].Value.Trim()
$tag = "v$version"

Write-Host ""
Write-Host "=== Building ParaEstate $tag ($Configuration) ===" -ForegroundColor Cyan
dotnet build $csprojPath -c $Configuration
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE."
}

$buildOutDir = Join-Path $repoRoot "src/ParaEstate/bin/$Configuration/netstandard2.1"
$dllPath = Join-Path $buildOutDir "ParaEstate.dll"
$pdbPath = Join-Path $buildOutDir "ParaEstate.pdb"

if (-not (Test-Path $dllPath)) {
    throw "Expected compiled DLL not found at: $dllPath"
}

# 3. Stage clean BepInEx/plugins/ParaEstate layout
$distPath = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $repoRoot $OutputDir }
$stageRoot = Join-Path $distPath "_stage_$tag"
$pluginStage = Join-Path $stageRoot "BepInEx/plugins/ParaEstate"
$locStage = Join-Path $pluginStage "Localization"
$assetsStage = Join-Path $pluginStage "Assets"

if (Test-Path $stageRoot) {
    Remove-Item -Path $stageRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $locStage, $assetsStage | Out-Null

Copy-Item -Path $dllPath -Destination $pluginStage -Force
if ($IncludePdb -and (Test-Path $pdbPath)) {
    Copy-Item -Path $pdbPath -Destination $pluginStage -Force
}
Copy-Item -Path (Join-Path $locDir "*.json") -Destination $locStage -Force
Copy-Item -Path (Join-Path $assetsDir "*.png") -Destination $assetsStage -Force
Copy-Item -Path $licensePath -Destination $pluginStage -Force
if (Test-Path $readmePath) {
    Copy-Item -Path $readmePath -Destination $pluginStage -Force
}

# 4. Build cross-platform zip (forward-slash entry paths)
$zipName = "ParaEstate-$tag.zip"
$zipPath = Join-Path $distPath $zipName
if (Test-Path $zipPath) {
    Remove-Item -Path $zipPath -Force
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    $stageFiles = Get-ChildItem -Path $stageRoot -Recurse -File | Sort-Object FullName
    $stagePrefix = (Resolve-Path $stageRoot).Path.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    foreach ($f in $stageFiles) {
        $rel = $f.FullName.Substring($stagePrefix.Length).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip,
            $f.FullName,
            $rel,
            [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null
    }
} finally {
    $zip.Dispose()
}

Remove-Item -Path $stageRoot -Recurse -Force

# 5. Generate SHA-256 checksum
$hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaPath = "$zipPath.sha256"
Set-Content -Path $shaPath -Value "$hash  $zipName" -Encoding ASCII

# 6. Generate release notes (formatted for UpdateCheckerService)
# Pull granular fix/feature commit titles from dev since the previous release bump,
# without polluting main's linear squash-merged history or leaking dev commit hashes.
$prevTag = $null
try {
    git fetch --tags --quiet 2>$null
} catch {}
try {
    $tags = git tag --sort=-creatordate 2>$null
    if ($tags) {
        $prevTag = $tags | Where-Object { $_ -ne $tag } | Select-Object -First 1
    }
} catch {}

$commitList = ""
$devRef = $null
try {
    git rev-parse --verify --quiet "dev" | Out-Null
    if ($LASTEXITCODE -eq 0) {
        $devRef = "dev"
    }
} catch {}

$rawSubjects = @()
try {
    if ($devRef) {
        $baseCommit = $null
        if ($prevTag) {
            $prevEsc = [regex]::Escape($prevTag.TrimStart('v'))
            $hit = git log $devRef --no-merges --pretty=format:"%H%x09%s" 2>$null |
                Where-Object { $_ -match "\tbump\s+to\s+v?$prevEsc\b" -or $_ -match "\tBump\s+version\s+to\s+v?$prevEsc\b" -or $_ -match "\bRelease\s+v?$prevEsc\b" } |
                Select-Object -First 1
            if ($hit) {
                $baseCommit = ($hit -split "`t")[0]
            }
        }

        if (-not $baseCommit) {
            # Fallback: find the previous version-bump commit strictly older than HEAD's version bump (if any).
            $bumps = @(git log $devRef --no-merges --pretty=format:"%H%x09%s" 2>$null |
                Where-Object { $_ -match "\tBump\s+version\s+to\s+v?\d+\.\d+\.\d+" })
            $currentEsc = [regex]::Escape($version)
            $otherBump = $bumps | Where-Object { $_ -notmatch "v?$currentEsc\b" } | Select-Object -First 1
            if ($otherBump) {
                $baseCommit = ($otherBump -split "`t")[0]
            }
        }

        if ($baseCommit) {
            $rawSubjects = @(git log "$baseCommit..$devRef" --no-merges --pretty=format:"%s" 2>$null)
        } else {
            $rawSubjects = @(git log -n 20 $devRef --no-merges --pretty=format:"%s" 2>$null)
        }
    } elseif ($prevTag) {
        $rawSubjects = @(git log "$prevTag..HEAD" --no-merges --pretty=format:"%s" 2>$null)
    } else {
        $rawSubjects = @(git log -n 20 --no-merges --pretty=format:"%s" 2>$null)
    }
} catch {}

$filteredSubjects = @($rawSubjects |
    ForEach-Object { $_.Trim() } |
    Where-Object {
        -not [string]::IsNullOrWhiteSpace($_) -and
        $_ -notmatch '^(Bump version to |Release v\d+\.\d+\.\d+|Merge |WIP\b)'
    } |
    ForEach-Object { "- $_" })

if ($filteredSubjects.Count -gt 0) {
    $commitList = $filteredSubjects -join "`n"
} else {
    $commitList = "- Maintenance and minor improvements."
}

$notesPath = Join-Path $distPath "RELEASE_NOTES-$tag.md"
$notes = @"
## ParaEstate $tag

- **Compatibility:** Paralives: $targetGame
- **Requirements:** BepInEx 5 (win_x64)
- **License:** GNU GPL-3.0

### Installation
1. Install **BepInEx 5 (win_x64)** in your Paralives game folder.
2. Extract ``$zipName`` directly into your Paralives game folder (so ``ParaEstate.dll`` is located at ``BepInEx/plugins/ParaEstate/ParaEstate.dll``).
3. Launch the game.

### Changes
$commitList

### Checksum (SHA-256)
``$hash  $zipName``
"@
Set-Content -Path $notesPath -Value $notes -Encoding UTF8

$zipSizeKb = [math]::Round((Get-Item $zipPath).Length / 1KB, 1)
Write-Host ""
Write-Host "=== Package Ready ===" -ForegroundColor Green
Write-Host "Zip:    $zipPath ($zipSizeKb KB)"
Write-Host "SHA256: $hash"
Write-Host "Notes:  $notesPath"

# 7. Optional GitHub Release upload via gh CLI
if ($Publish) {
    $ghCmd = Get-Command gh -ErrorAction SilentlyContinue
    if (-not $ghCmd) {
        throw "GitHub CLI ('gh') is not installed. Install it via 'winget install GitHub.cli' or upload $zipPath manually at https://github.com/$ghOwner/$ghRepo/releases/new."
    }

    $dirty = git status --porcelain
    if ($dirty) {
        Write-Warning "Working tree has uncommitted changes. Make sure you commit and push before publishing a final release."
    }

    $ghArgs = @(
        "release", "create", $tag,
        $zipPath, $shaPath,
        "--repo", "$ghOwner/$ghRepo",
        "--title", "ParaEstate $tag",
        "--notes-file", $notesPath
    )
    if ($Draft) {
        $ghArgs += "--draft"
    }

    Write-Host ""
    Write-Host "Publishing release $tag to $ghOwner/$ghRepo..." -ForegroundColor Cyan
    & gh @ghArgs
    if ($LASTEXITCODE -ne 0) {
        throw "gh release create failed with exit code $LASTEXITCODE."
    }
    Write-Host "Release $tag published successfully!" -ForegroundColor Green
}
