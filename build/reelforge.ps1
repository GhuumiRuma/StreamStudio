<#
.SYNOPSIS
    Builds a pinned copy of the owner's ReelForge editor for local, offline embedding.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$revision = 'bf4333ae27c0bc75c84cbf17dd30eb733d36bda3'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root 'artifacts\reelforge'
$source = Join-Path $work "reelforge-$revision"
$dist = Join-Path $work 'dist'
$stamp = Join-Path $dist 'streamstudio-build.txt'
$inputs = $revision + (Get-FileHash (Join-Path $PSScriptRoot 'ReelForgeEntry.ts')).Hash `
    + (Get-FileHash (Join-Path $PSScriptRoot 'ReelForgeBridge.ts')).Hash `
    + (Get-FileHash (Join-Path $PSScriptRoot 'ReelForgeCaptionGuards.ts')).Hash `
    + (Get-FileHash $PSCommandPath).Hash
if ((Test-Path (Join-Path $dist 'index.html')) -and (Test-Path $stamp) -and (Get-Content -Raw $stamp).Trim() -eq $inputs) { return }

New-Item -ItemType Directory -Force -Path $work | Out-Null
if (-not (Test-Path (Join-Path $source 'package.json'))) {
    $zip = Join-Path $work "$revision.zip"
    Invoke-WebRequest "https://codeload.github.com/GhuumiRuma/reelforge/zip/$revision" -OutFile $zip
    Expand-Archive -LiteralPath $zip -DestinationPath $work -Force
    Remove-Item -LiteralPath $zip -Force
}

Copy-Item (Join-Path $PSScriptRoot 'ReelForgeEntry.ts') (Join-Path $source 'src\streamstudioEntry.ts') -Force
Copy-Item (Join-Path $PSScriptRoot 'ReelForgeBridge.ts') (Join-Path $source 'src\streamstudioBridge.ts') -Force
Copy-Item (Join-Path $PSScriptRoot 'ReelForgeCaptionGuards.ts') (Join-Path $source 'src\streamstudioCaptionGuards.ts') -Force
$html = Join-Path $source 'index.html'
$original = Get-Content -Raw $html
if ($original -notmatch '/src/(main\.tsx|streamstudioEntry\.ts)') { throw 'ReelForge entry point changed; review the integration.' }
$original.Replace('/src/main.tsx', '/src/streamstudioEntry.ts') | Set-Content $html -Encoding utf8

# Stream Studio is a local, versioned embed rather than an independently updated PWA. A WebView2 host otherwise
# registers ReelForge's browser service worker and can keep serving assets from an older Stream Studio installation.
$main = Join-Path $source 'src\main.tsx'
$mainOriginal = Join-Path $source 'main.tsx.orig'
if (-not (Test-Path -LiteralPath $mainOriginal)) { Copy-Item -LiteralPath $main -Destination $mainOriginal }
$text = [System.IO.File]::ReadAllText($mainOriginal)
$serviceWorkerAnchor = "// The Android app updates by installing a new APK, so it doesn't use the offline service worker.`nconst updateSW = isNativeApp()"
$serviceWorkerGuard = "// Native and locally embedded builds update with their host app, so they don't use the offline service worker.`nconst updateSW = isNativeApp() || !!window.chrome?.webview"
if ([regex]::Matches($text, [regex]::Escape($serviceWorkerAnchor)).Count -ne 1) {
    throw 'ReelForge service worker registration changed; review the integration.'
}
[System.IO.File]::WriteAllText($main, $text.Replace($serviceWorkerAnchor, $serviceWorkerGuard), [System.Text.UTF8Encoding]::new($false))

# ReelForge's auto-captions would otherwise (1) fetch the speech engine from a public CDN, with no integrity check,
# and (2) fetch each speech model from its host's moving "main" branch. ReelForgeCaptionGuards.ts makes captions
# use the engine already bundled with the editor and fetch only the reviewed version of each model. Anything
# unexpected stops the build so the change gets looked at. The lasting fix belongs upstream in GhuumiRuma/reelforge.
$captions = Join-Path $source 'src\engine\captions.worker.ts'
$captionsOriginal = Join-Path $source 'captions.worker.ts.orig'
if (-not (Test-Path -LiteralPath $captionsOriginal)) {
    if (-not (Test-Path -LiteralPath $captions)) { throw 'ReelForge captions engine changed; review the integration.' }
    Copy-Item -LiteralPath $captions -Destination $captionsOriginal
}
$text = [System.IO.File]::ReadAllText($captionsOriginal)
$importLine = "import { env, pipeline } from '@huggingface/transformers';"
$envLine = 'env.allowLocalModels = false;'
foreach ($anchor in @($importLine, $envLine)) {
    if ([regex]::Matches($text, [regex]::Escape($anchor)).Count -ne 1) { throw 'ReelForge captions engine changed; review the integration.' }
}
$guardImport = "import { installCaptionGuards } from '../streamstudioCaptionGuards';"
$guardCall = @(
    "// Stream Studio: keep the speech engine inside the editor and fetch only the reviewed speech models."
    "installCaptionGuards(env);"
) -join "`n"
$text = $text.Replace($importLine, "$importLine`n$guardImport").Replace($envLine, "$envLine`n$guardCall")
[System.IO.File]::WriteAllText($captions, $text, [System.Text.UTF8Encoding]::new($false))

$oldBase = $env:CAPACITOR_BUILD
$oldSha = $env:GITHUB_SHA
Push-Location $source
try {
    if (-not (Test-Path 'node_modules\.bin\vite.cmd')) {
        # --ignore-scripts: the build doesn't need any package's install script, and install scripts are how a
        # poisoned npm package would run its own code on this PC. Package contents are checked against the lock file.
        & npm.cmd ci --no-audit --no-fund --ignore-scripts
        if ($LASTEXITCODE -ne 0) { throw 'Restoring the pinned ReelForge dependencies failed.' }
    }
    $env:CAPACITOR_BUILD = '1'
    $env:GITHUB_SHA = $revision
    & npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw 'Building ReelForge failed.' }
    if (-not (Test-Path 'dist\index.html')) { throw 'ReelForge did not produce an editor.' }
    foreach ($legal in @('LICENSE', 'THIRD_PARTY_NOTICES.md')) {
        if (-not (Test-Path (Join-Path 'dist' $legal))) { throw "ReelForge did not include $legal." }
    }
    # Start empty so a file from an earlier build (such as a captions engine made before a patch) can't ship.
    if (Test-Path -LiteralPath $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    Copy-Item 'dist\*' $dist -Recurse -Force
    $licences = Join-Path $dist 'licences'
    New-Item -ItemType Directory -Force -Path $licences | Out-Null
    Copy-Item 'package-lock.json' (Join-Path $licences 'dependency-lock.json') -Force
    Get-ChildItem 'node_modules' -Recurse -File -Include 'LICENSE','LICENSE.txt','LICENSE.md','LICENSE-MIT','NOTICE','NOTICE.txt' | ForEach-Object {
        $relative = [System.IO.Path]::GetRelativePath((Join-Path $source 'node_modules'), $_.FullName)
        $destination = Join-Path $licences $relative
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $destination -Force
    }
    # Keep the MPL-licensed editor libraries' corresponding source beside their licences.
    foreach ($package in @('mediabunny', '@mediabunny\aac-encoder')) {
        $library = Join-Path $source "node_modules\$package"
        $librarySource = Join-Path $library 'src'
        if (Test-Path $librarySource) {
            $destination = Join-Path $licences "$package\source"
            New-Item -ItemType Directory -Force -Path $destination | Out-Null
            Copy-Item (Join-Path $librarySource '*') $destination -Recurse -Force
        }
    }
    $inputs | Set-Content $stamp -Encoding ascii
}
finally {
    $env:CAPACITOR_BUILD = $oldBase
    $env:GITHUB_SHA = $oldSha
    Pop-Location
}
