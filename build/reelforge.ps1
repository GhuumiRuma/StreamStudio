<#
.SYNOPSIS
    Builds a pinned copy of the owner's ReelForge editor for local, offline embedding.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$revision = 'ea21949a77bb3ecef5606b51d4fbea5e59953d21'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root 'artifacts\reelforge'
$source = Join-Path $work "reelforge-$revision"
$dist = Join-Path $work 'dist'
$stamp = Join-Path $dist 'streamstudio-build.txt'
$inputs = $revision + (Get-FileHash (Join-Path $PSScriptRoot 'ReelForgeEntry.ts')).Hash `
    + (Get-FileHash (Join-Path $PSScriptRoot 'ReelForgeBridge.ts')).Hash `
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
$html = Join-Path $source 'index.html'
$original = Get-Content -Raw $html
if ($original -notmatch '/src/(main\.tsx|streamstudioEntry\.ts)') { throw 'ReelForge entry point changed; review the integration.' }
$original.Replace('/src/main.tsx', '/src/streamstudioEntry.ts') | Set-Content $html -Encoding utf8

$oldBase = $env:CAPACITOR_BUILD
$oldSha = $env:GITHUB_SHA
Push-Location $source
try {
    if (-not (Test-Path 'node_modules\.bin\vite.cmd')) {
        & npm.cmd ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw 'Restoring the pinned ReelForge dependencies failed.' }
    }
    $env:CAPACITOR_BUILD = '1'
    $env:GITHUB_SHA = $revision
    & npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw 'Building ReelForge failed.' }
    if (-not (Test-Path 'dist\index.html')) { throw 'ReelForge did not produce an editor.' }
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
