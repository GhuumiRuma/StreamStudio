<#
.SYNOPSIS
    Downloads, verifies and silently installs a published Stream Studio release.

.DESCRIPTION
    Resolves a published, non-prerelease of Stream Studio, downloads its Windows installer and checksum list,
    verifies the installer SHA-256 and GitHub build attestation for the exact commit named by the release tag,
    then runs the per-user Velopack installer. GitHub CLI must be installed and authenticated (or
    GH_TOKEN/GITHUB_TOKEN must be set).

    The installer runs in the current Windows user's context. It is not a machine-wide installer and must not
    run as SYSTEM unless SYSTEM is the intended user. A real install stops if Stream Studio is running.

.PARAMETER Release
    'latest' for the latest stable release, or an exact tag such as v0.14.0.

.PARAMETER Repository
    The GitHub repository that owns the release and build attestation.

.PARAMETER Force
    Reinstall the selected version or allow a rollback from a newer installed version.

.EXAMPLE
    pwsh .\build\install-latest.ps1 -WhatIf

.EXAMPLE
    pwsh .\build\install-latest.ps1 -Release v0.14.0
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [ValidatePattern('^(?:latest|v\d+\.\d+\.\d+)$')]
    [string]$Release = 'latest',

    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_.-]+$')]
    [string]$Repository = 'GhuumiRuma/StreamStudio',

    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$InstallerAsset = 'StreamStudio-win-Setup.exe'
$ChecksumAsset = 'SHA256SUMS.txt'
$ReleaseWorkflow = "github.com/$Repository/.github/workflows/release.yml"

function Invoke-Gh {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments,

        [Parameter(Mandatory)]
        [string]$Operation
    )

    $output = @(& $script:GhPath @Arguments)
    if ($LASTEXITCODE -ne 0) {
        throw "$Operation failed (gh exit code $LASTEXITCODE)."
    }

    return $output
}

function Get-ReleaseInfo {
    $arguments = @('release', 'view')
    if ($Release -ine 'latest') {
        $arguments += $Release
    }

    $arguments += @(
        '--repo', $Repository,
        '--json', 'tagName,isDraft,isPrerelease,publishedAt,assets'
    )
    $json = (Invoke-Gh -Arguments $arguments -Operation 'Looking up the published release') -join "`n"
    try {
        $info = $json | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        throw "GitHub CLI returned invalid release metadata: $($_.Exception.Message)"
    }

    if ([string]::IsNullOrWhiteSpace([string]$info.tagName)) {
        throw 'The selected release has no tag.'
    }
    if ($info.isDraft) {
        throw "Release $($info.tagName) is a draft and cannot be installed."
    }
    if ($info.isPrerelease) {
        throw "Release $($info.tagName) is a prerelease and cannot be installed by this process."
    }
    if ([string]::IsNullOrWhiteSpace([string]$info.publishedAt)) {
        throw "Release $($info.tagName) has not been published."
    }
    if ($info.tagName -notmatch '^v(?<version>\d+\.\d+\.\d+)$') {
        throw "Release tag '$($info.tagName)' is not a stable Stream Studio version tag such as v0.14.0."
    }
    $releaseVersion = [version]$Matches.version

    foreach ($asset in @($InstallerAsset, $ChecksumAsset)) {
        $count = @($info.assets | Where-Object { $_.name -ceq $asset }).Count
        if ($count -ne 1) {
            throw "Release $($info.tagName) must contain exactly one '$asset' asset; found $count."
        }
    }

    $sourceDigest = ((Invoke-Gh -Arguments @(
        'api', "repos/$Repository/commits/$($info.tagName)",
        '--jq', '.sha'
    ) -Operation "Resolving the release tag $($info.tagName) to a commit") -join "`n").Trim()
    if ($sourceDigest -notmatch '^[0-9a-f]{40}$') {
        throw "Release tag $($info.tagName) did not resolve to a full commit SHA."
    }

    return [pscustomobject]@{
        TagName      = [string]$info.tagName
        Version      = $releaseVersion
        SourceDigest = $sourceDigest
    }
}

function Get-InstalledStreamStudio {
    $localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    if ([string]::IsNullOrWhiteSpace($localAppData)) {
        throw 'Windows did not provide a Local Application Data folder.'
    }

    $exe = Join-Path $localAppData 'StreamStudio\current\StreamStudio.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        return $null
    }

    $file = Get-Item -LiteralPath $exe
    $version = [string]$file.VersionInfo.ProductVersion
    return [pscustomobject]@{
        ExePath = $file.FullName
        Version = $version
    }
}

function Get-InstalledNumericVersion {
    param([AllowNull()][string]$ProductVersion)

    if ([string]::IsNullOrWhiteSpace($ProductVersion)) {
        return $null
    }

    $match = [regex]::Match($ProductVersion, '^(?<version>\d+\.\d+\.\d+)(?:\.\d+)?(?:\+.*)?$')
    if (-not $match.Success) {
        return $null
    }

    return [version]$match.Groups['version'].Value
}

function Get-InstallerChecksum {
    param([Parameter(Mandatory)][string]$ChecksumPath)

    $expected = @()
    foreach ($line in Get-Content -LiteralPath $ChecksumPath) {
        if ($line -match '^(?<hash>[0-9A-Fa-f]{64})\s+\*?(?<name>.+)$' -and $Matches.name -ceq $InstallerAsset) {
            $expected += $Matches.hash
        }
    }

    if ($expected.Count -ne 1) {
        throw "$ChecksumAsset must contain exactly one checksum for '$InstallerAsset'; found $($expected.Count)."
    }

    return $expected[0]
}

function Write-StepSummary {
    param(
        [Parameter(Mandatory)]
        [string]$Status,

        [Parameter(Mandatory)]
        [string]$Tag
    )

    if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_STEP_SUMMARY)) {
        $summary = @(
            '### Stream Studio deployment'
            ''
            "- Release: ``$Tag``"
            "- Result: $Status"
        )
        Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value ($summary -join "`n") -Encoding utf8 -WhatIf:$false
    }
}

if (-not $IsWindows) {
    throw 'This installer only supports Windows.'
}

$command = Get-Command 'gh' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $command) {
    throw 'GitHub CLI (gh) is required. Install it and sign in before running this script.'
}
$script:GhPath = $command.Source

$releaseInfo = Get-ReleaseInfo
$installed = Get-InstalledStreamStudio
if ($installed -and -not $Force) {
    $installedVersion = Get-InstalledNumericVersion -ProductVersion $installed.Version
    if ($installedVersion -eq $releaseInfo.Version) {
        Write-Host "Stream Studio $($releaseInfo.TagName) is already installed." -ForegroundColor Green
        Write-StepSummary -Status 'already current' -Tag $releaseInfo.TagName
        return
    }
    if ($installedVersion -and $installedVersion -gt $releaseInfo.Version) {
        throw "Stream Studio $($installed.Version) is newer than $($releaseInfo.TagName). Pass -Force only to approve a rollback."
    }
    if (-not $installedVersion) {
        throw "The installed product version '$($installed.Version)' cannot be compared with $($releaseInfo.TagName). Pass -Force to approve replacing it."
    }
}

$tempParent = if (-not [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) {
    $env:RUNNER_TEMP
} else {
    [IO.Path]::GetTempPath()
}
if (-not (Test-Path -LiteralPath $tempParent -PathType Container)) {
    New-Item -ItemType Directory -Path $tempParent -Force -WhatIf:$false | Out-Null
}
$stage = Join-Path $tempParent ("StreamStudio-deploy-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -WhatIf:$false | Out-Null

try {
    Write-Host "==> Downloading $($releaseInfo.TagName)" -ForegroundColor Cyan
    Invoke-Gh -Arguments @(
        'release', 'download', $releaseInfo.TagName,
        '--repo', $Repository,
        '--pattern', $InstallerAsset,
        '--pattern', $ChecksumAsset,
        '--dir', $stage
    ) -Operation "Downloading release $($releaseInfo.TagName)" | Out-Null

    $installer = Join-Path $stage $InstallerAsset
    $checksums = Join-Path $stage $ChecksumAsset
    if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) {
        throw "GitHub did not download '$InstallerAsset'."
    }
    if (-not (Test-Path -LiteralPath $checksums -PathType Leaf)) {
        throw "GitHub did not download '$ChecksumAsset'."
    }

    $expectedHash = Get-InstallerChecksum -ChecksumPath $checksums
    $actualHash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
    if (-not [string]::Equals($expectedHash, $actualHash, [StringComparison]::OrdinalIgnoreCase)) {
        throw "SHA-256 verification failed for '$InstallerAsset'. Expected $expectedHash, got $actualHash."
    }
    Write-Host "SHA-256 verified: $actualHash" -ForegroundColor Green

    $attestationOutput = Invoke-Gh -Arguments @(
        'attestation', 'verify', $installer,
        '--repo', $Repository,
        '--signer-workflow', $ReleaseWorkflow,
        '--source-ref', 'refs/heads/main',
        '--source-digest', $releaseInfo.SourceDigest,
        '--deny-self-hosted-runners'
    ) -Operation 'GitHub attestation verification'
    $attestationOutput | ForEach-Object { Write-Host $_ }
    Write-Host 'GitHub build attestation verified.' -ForegroundColor Green

    $target = "Stream Studio $($releaseInfo.TagName)"
    if (-not $PSCmdlet.ShouldProcess($target, 'Run the verified per-user installer silently')) {
        Write-StepSummary -Status 'verified; installation skipped by WhatIf' -Tag $releaseInfo.TagName
        return
    }

    $running = @(Get-Process -Name 'StreamStudio' -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        throw 'Stream Studio is running. Stop the stream and close the app before installing an update.'
    }

    $process = Start-Process -FilePath $installer -ArgumentList '--silent' -Wait -PassThru -NoNewWindow
    if ($process.ExitCode -ne 0) {
        throw "Stream Studio installer failed with exit code $($process.ExitCode)."
    }

    $after = Get-InstalledStreamStudio
    if (-not $after) {
        throw 'The installer exited successfully, but StreamStudio.exe was not found in the current user installation.'
    }
    $afterVersion = Get-InstalledNumericVersion -ProductVersion $after.Version
    if ($afterVersion -ne $releaseInfo.Version) {
        throw "The installer exited successfully, but the installed version is '$($after.Version)', not '$($releaseInfo.TagName)'."
    }

    Write-Host "Installed Stream Studio $($releaseInfo.TagName)." -ForegroundColor Green
    Write-StepSummary -Status 'installed' -Tag $releaseInfo.TagName
}
finally {
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force -WhatIf:$false
    }
}
