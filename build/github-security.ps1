#Requires -Version 7.0
<#
.SYNOPSIS
    Checks, and with -Apply switches on, the GitHub-side security settings Stream Studio's repository should have.

.DESCRIPTION
    Prints a plain-words list of the protections that live on GitHub's side of the repository:
      - two-factor sign-in on your GitHub account
      - Dependabot alerts and security updates (a package with a known flaw is flagged, and a fix is proposed)
      - secret scanning and push protection (a password or key committed by mistake is caught, or blocked)
      - private reporting of security problems, and locked (immutable) releases
      - locked-down GitHub Actions: only commit-pinned actions, a read-only token, and outside contributors' runs
        wait for your OK
      - a "Protect main" ruleset: main changes only through pull requests whose tests pass; no force-push, no delete
      - a "release" environment: a release build waits for the owner's OK (.github/workflows/release.yml)

    Without -Apply it only reads; nothing is changed. With -Apply it switches on what's missing, then checks again.
    It only ever tightens things, so running it again is always safe. The "Protect main" ruleset and the "release"
    environment are owned by this script: -Apply puts them back to exactly the definition in this file (put any
    extra rules of your own in a ruleset with another name).

    On GitHub's free plan some of these can't be switched on while the repository is private. They show as LATER:
    run this again right after the repository is made public.

    Needs the GitHub CLI (gh), signed in as the repository's owner (gh auth login).

.PARAMETER Repo
    owner/name of the repository. Defaults to GhuumiRuma/StreamStudio.

.PARAMETER Apply
    Switch on what's missing. Add -WhatIf to see exactly what would be sent to GitHub, without changing anything.

.EXAMPLE
    pwsh build/github-security.ps1

.EXAMPLE
    pwsh build/github-security.ps1 -Apply
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')]
    [string]$Repo = 'GhuumiRuma/StreamStudio',
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'

$RulesetName = 'Protect main'
$EnvironmentName = 'release'
$RequiredCheck = 'build-and-test'    # the job id in .github/workflows/ci.yml
$GitHubActionsAppId = 15368          # GitHub's own id for "GitHub Actions", so a lookalike check can't stand in for it

# Calls the GitHub API through gh. Never throws on an HTTP error: look at .Ok / .Status / .Message.
function Invoke-Gh {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][ValidateSet('GET', 'POST', 'PUT', 'PATCH')][string]$Method,
        [Parameter(Mandatory)][string]$Path,
        $Body
    )
    $json = if ($null -ne $Body) { ConvertTo-Json -InputObject $Body -Depth 10 -Compress }
    if ($Method -ne 'GET' -and -not $PSCmdlet.ShouldProcess($Path, "$Method $json")) {
        return [pscustomobject]@{ Ok = $true; Status = 200; Data = $null; Message = '' }
    }

    $ErrorActionPreference = 'Continue'
    $ghArgs = @('api', '--method', $Method, '-H', 'Accept: application/vnd.github+json', '-H', 'X-GitHub-Api-Version: 2022-11-28', $Path)
    $raw = if ($json) { $json | & gh @ghArgs --input - 2>&1 } else { & gh @ghArgs 2>&1 }
    $code = $LASTEXITCODE

    $errorText = (@($raw) | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" }) -join ' '
    $outText = (@($raw) | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" }) -join "`n"
    $data = $null
    if ($outText.Trim()) { try { $data = $outText | ConvertFrom-Json } catch { $data = $null } }

    if ($code -eq 0) { return [pscustomobject]@{ Ok = $true; Status = 200; Data = $data; Message = '' } }
    $status = if ($errorText -match '\(HTTP (\d{3})\)') { [int]$Matches[1] } else { 0 }
    $message = if ($data -and $data.PSObject.Properties['message']) { [string]$data.message } else { $errorText.Trim() }
    [pscustomobject]@{ Ok = $false; Status = $status; Data = $data; Message = $message }
}

# Reads $Object.a.b.c, giving $null (not an error) when any step is missing.
function Get-Prop {
    param($Object, [string]$Path)
    foreach ($name in $Path.Split('.')) {
        if ($null -eq $Object) { return $null }
        $property = $Object.PSObject.Properties[$name]
        if ($null -eq $property) { return $null }
        $Object = $property.Value
    }
    $Object
}

function Get-Json {
    param([Parameter(Mandatory)][string]$Path)
    $r = Invoke-Gh -Method GET -Path $Path
    if (-not $r.Ok) { throw "$($r.Message) (HTTP $($r.Status))" }
    $r.Data
}

function Send-Gh {
    param([Parameter(Mandatory)][string]$Method, [Parameter(Mandatory)][string]$Path, $Body)
    $r = Invoke-Gh -Method $Method -Path $Path -Body $Body
    if (-not $r.Ok) { throw "$($r.Message) (HTTP $($r.Status))" }
}

function Set-RepoSecurity {
    param($Ctx, [hashtable]$Settings)
    Send-Gh -Method PATCH -Path "repos/$($Ctx.Repo)" -Body @{ security_and_analysis = $Settings }
}

function New-RulesetBody {
    [ordered]@{
        name          = $RulesetName
        target        = 'branch'
        enforcement   = 'active'
        conditions    = @{ ref_name = @{ include = @('~DEFAULT_BRANCH'); exclude = @() } }
        # Nobody can skip these rules, not even the owner: a stolen sign-in can't push straight to main either.
        bypass_actors = @()
        rules         = @(
            @{ type = 'deletion' }
            @{ type = 'non_fast_forward' }
            # Every change goes through a pull request. No second reviewer is required (you work alone, and you
            # can't approve your own pull request); the tests are what must pass.
            @{
                type       = 'pull_request'
                parameters = @{
                    required_approving_review_count   = 0
                    dismiss_stale_reviews_on_push     = $true
                    require_code_owner_review         = $false
                    require_last_push_approval        = $false
                    required_review_thread_resolution = $false
                }
            }
            @{
                type       = 'required_status_checks'
                parameters = @{
                    strict_required_status_checks_policy = $false
                    required_status_checks               = @(@{ context = $RequiredCheck; integration_id = $GitHubActionsAppId })
                }
            }
        )
    }
}

function New-EnvironmentBody {
    param([Parameter(Mandatory)][int64]$ReviewerId)
    [ordered]@{
        wait_timer               = 0
        # You are the only reviewer; with this on you couldn't approve your own release.
        prevent_self_review      = $false
        reviewers                = @(@{ type = 'User'; id = $ReviewerId })
        # Only the main branch may start a release.
        deployment_branch_policy = @{ protected_branches = $false; custom_branch_policies = $true }
    }
}

function Find-Ruleset {
    param([Parameter(Mandatory)][string]$Repo)
    $list = Get-Json "repos/$Repo/rulesets"
    @($list) | Where-Object { $_ -and $_.name -eq $RulesetName } | Select-Object -First 1
}

function Test-Ruleset {
    param($Ruleset)
    if ((Get-Prop $Ruleset 'enforcement') -ne 'active') { return $false }
    if ((Get-Prop $Ruleset 'target') -ne 'branch') { return $false }
    if (@(Get-Prop $Ruleset 'bypass_actors' | Where-Object { $null -ne $_ }).Count -gt 0) { return $false }
    if (@(Get-Prop $Ruleset 'conditions.ref_name.include') -notcontains '~DEFAULT_BRANCH') { return $false }
    # An exclude list could take main itself out of the ruleset.
    if (@(Get-Prop $Ruleset 'conditions.ref_name.exclude' | Where-Object { $null -ne $_ }).Count -gt 0) { return $false }
    $rules = @(Get-Prop $Ruleset 'rules' | Where-Object { $null -ne $_ })
    $types = @($rules | ForEach-Object { $_.type })
    foreach ($type in 'deletion', 'non_fast_forward', 'pull_request', 'required_status_checks') {
        if ($types -notcontains $type) { return $false }
    }
    # The check must come from GitHub Actions too: a same-named check from any other source doesn't count.
    $statusChecks = @($rules | Where-Object { $_.type -eq 'required_status_checks' } |
            ForEach-Object { $_.parameters.required_status_checks })
    @($statusChecks | Where-Object { $_.context -eq $RequiredCheck -and $_.integration_id -eq $GitHubActionsAppId }).Count -gt 0
}

function Test-Environment {
    param($Ctx)
    $r = Invoke-Gh -Method GET -Path "repos/$($Ctx.Repo)/environments/$EnvironmentName"
    if (-not $r.Ok) {
        if ($r.Status -eq 404) { return $false }
        throw "$($r.Message) (HTTP $($r.Status))"
    }
    $environment = $r.Data
    # Any one required reviewer can approve a release, so the owner has to be the only reviewer, and a person, not a team.
    $reviewers = @(Get-Prop $environment 'protection_rules' | Where-Object { $_.type -eq 'required_reviewers' } |
            ForEach-Object { $_.reviewers } | Where-Object { $null -ne $_ })
    if ($reviewers.Count -ne 1) { return $false }
    if ($reviewers[0].type -ne 'User' -or (Get-Prop $reviewers[0] 'reviewer.id') -ne $Ctx.OwnerId) { return $false }
    if (-not (Get-Prop $environment 'deployment_branch_policy.custom_branch_policies')) { return $false }
    $policies = Get-Json "repos/$($Ctx.Repo)/environments/$EnvironmentName/deployment-branch-policies"
    @(Get-Prop $policies 'branch_policies' | Where-Object { $_.name -eq 'main' }).Count -gt 0
}

function Set-Environment {
    param($Ctx)
    $path = "repos/$($Ctx.Repo)/environments/$EnvironmentName"
    Send-Gh -Method PUT -Path $path -Body (New-EnvironmentBody -ReviewerId $Ctx.OwnerId)
    $existing = Invoke-Gh -Method GET -Path "$path/deployment-branch-policies"
    $hasMain = $existing.Ok -and @(Get-Prop $existing.Data 'branch_policies' | Where-Object { $_.name -eq 'main' }).Count -gt 0
    if (-not $hasMain) { Send-Gh -Method POST -Path "$path/deployment-branch-policies" -Body @{ name = 'main'; type = 'branch' } }
}

# One entry per protection. Test returns $true when it's on (or throws when GitHub won't say); Fix switches it on.
# Public = can't be switched on while the repository is private (GitHub's free plan).
function Get-Checks {
    @(
        [pscustomobject]@{
            Title    = 'Two-factor sign-in on your GitHub account'
            Public   = $false
            Optional = $false
            Where    = 'your profile picture > Settings > Password and authentication'
            Test     = { param($c) (Get-Json 'user').two_factor_authentication -eq $true }
            Fix      = $null
        }
        [pscustomobject]@{
            Title    = 'Dependabot alerts: warns when a package has a known flaw'
            Public   = $false
            Optional = $false
            Where    = 'Settings > Advanced Security > Dependabot alerts'
            Test     = {
                param($c)
                $r = Invoke-Gh -Method GET -Path "repos/$($c.Repo)/vulnerability-alerts"
                if ($r.Ok) { return $true }
                if ($r.Status -eq 404) { return $false }
                throw "$($r.Message) (HTTP $($r.Status))"
            }
            Fix      = { param($c) Send-Gh -Method PUT -Path "repos/$($c.Repo)/vulnerability-alerts" }
        }
        [pscustomobject]@{
            Title    = 'Dependabot security updates: opens a fix for those flaws'
            Public   = $false
            Optional = $false
            Where    = 'Settings > Advanced Security > Dependabot security updates'
            Test     = { param($c) (Get-Json "repos/$($c.Repo)/automated-security-fixes").enabled -eq $true }
            Fix      = { param($c) Send-Gh -Method PUT -Path "repos/$($c.Repo)/automated-security-fixes" }
        }
        [pscustomobject]@{
            Title    = 'Secret scanning: spots a password or key committed by mistake'
            Public   = $true
            Optional = $false
            Where    = 'Settings > Advanced Security > Secret Protection'
            Test     = { param($c) (Get-Prop $c.Info 'security_and_analysis.secret_scanning.status') -eq 'enabled' }
            Fix      = { param($c) Set-RepoSecurity $c @{ secret_scanning = @{ status = 'enabled' } } }
        }
        [pscustomobject]@{
            Title    = 'Push protection: blocks a push that contains a secret'
            Public   = $true
            Optional = $false
            Where    = 'Settings > Advanced Security > Secret Protection > Push protection'
            Test     = { param($c) (Get-Prop $c.Info 'security_and_analysis.secret_scanning_push_protection.status') -eq 'enabled' }
            Fix      = { param($c) Set-RepoSecurity $c @{ secret_scanning_push_protection = @{ status = 'enabled' } } }
        }
        [pscustomobject]@{
            Title    = 'Extra secret patterns: private keys, passwords in links (nice to have)'
            Public   = $true
            Optional = $true
            Where    = 'Settings > Advanced Security > Secret Protection > Scan for generic secrets'
            Test     = { param($c) (Get-Prop $c.Info 'security_and_analysis.secret_scanning_non_provider_patterns.status') -eq 'enabled' }
            Fix      = { param($c) Set-RepoSecurity $c @{ secret_scanning_non_provider_patterns = @{ status = 'enabled' } } }
        }
        [pscustomobject]@{
            Title    = 'Private reporting: people can tell you about a problem in private'
            Public   = $true
            Optional = $false
            Where    = 'Settings > Advanced Security > Private vulnerability reporting'
            Test     = { param($c) (Get-Json "repos/$($c.Repo)/private-vulnerability-reporting").enabled -eq $true }
            Fix      = { param($c) Send-Gh -Method PUT -Path "repos/$($c.Repo)/private-vulnerability-reporting" }
        }
        [pscustomobject]@{
            Title    = 'Locked releases: a published release''s files can''t be swapped later'
            Public   = $false
            Optional = $false
            Where    = 'Settings > General > Releases > Enable release immutability'
            Test     = { param($c) (Get-Json "repos/$($c.Repo)/immutable-releases").enabled -eq $true }
            Fix      = { param($c) Send-Gh -Method PUT -Path "repos/$($c.Repo)/immutable-releases" }
        }
        [pscustomobject]@{
            Title    = 'Actions: only actions pinned to an exact version may run'
            Public   = $false
            Optional = $false
            Where    = 'Settings > Actions > General > Require actions to be pinned to a full-length commit SHA'
            Test     = { param($c) (Get-Json "repos/$($c.Repo)/actions/permissions").sha_pinning_required -eq $true }
            Fix      = {
                param($c)
                $current = Get-Json "repos/$($c.Repo)/actions/permissions"
                Send-Gh -Method PUT -Path "repos/$($c.Repo)/actions/permissions" -Body @{
                    enabled              = $current.enabled
                    allowed_actions      = $current.allowed_actions
                    sha_pinning_required = $true
                }
            }
        }
        [pscustomobject]@{
            Title    = 'Actions: workflows only read the repository, and can''t approve pull requests'
            Public   = $false
            Optional = $false
            Where    = 'Settings > Actions > General > Workflow permissions'
            Test     = {
                param($c)
                $p = Get-Json "repos/$($c.Repo)/actions/permissions/workflow"
                $p.default_workflow_permissions -eq 'read' -and $p.can_approve_pull_request_reviews -eq $false
            }
            Fix      = {
                param($c)
                Send-Gh -Method PUT -Path "repos/$($c.Repo)/actions/permissions/workflow" -Body @{
                    default_workflow_permissions     = 'read'
                    can_approve_pull_request_reviews = $false
                }
            }
        }
        [pscustomobject]@{
            Title    = 'Actions: an outside contributor''s automated runs wait for your OK'
            Public   = $true
            Optional = $false
            Where    = 'Settings > Actions > General > Fork pull request workflows'
            Test     = { param($c) (Get-Json "repos/$($c.Repo)/actions/permissions/fork-pr-contributor-approval").approval_policy -eq 'all_external_contributors' }
            Fix      = {
                param($c)
                Send-Gh -Method PUT -Path "repos/$($c.Repo)/actions/permissions/fork-pr-contributor-approval" -Body @{ approval_policy = 'all_external_contributors' }
            }
        }
        [pscustomobject]@{
            Title    = 'Protect main: only pull requests whose tests pass; no force-push, no delete'
            Public   = $true
            Optional = $false
            Where    = 'Settings > Rules > Rulesets'
            Test     = {
                param($c)
                $found = Find-Ruleset $c.Repo
                if (-not $found) { return $false }
                Test-Ruleset (Get-Json "repos/$($c.Repo)/rulesets/$($found.id)")
            }
            Fix      = {
                param($c)
                $found = Find-Ruleset $c.Repo
                if ($found) { Send-Gh -Method PUT -Path "repos/$($c.Repo)/rulesets/$($found.id)" -Body (New-RulesetBody) }
                else { Send-Gh -Method POST -Path "repos/$($c.Repo)/rulesets" -Body (New-RulesetBody) }
            }
        }
        [pscustomobject]@{
            Title    = 'Release approval: a release build waits for your OK, and only runs from main'
            Public   = $true
            Optional = $false
            Where    = 'Settings > Environments > New environment > "release"'
            Test     = { param($c) Test-Environment $c }
            Fix      = { param($c) Set-Environment $c }
        }
    ) | ForEach-Object {
        $_ | Add-Member -NotePropertyName State -NotePropertyValue '' -PassThru |
            Add-Member -NotePropertyName Detail -NotePropertyValue '' -PassThru
    }
}

function Get-State {
    param($Check, $Ctx)
    try { if (& $Check.Test $Ctx) { 'ON' } else { 'OFF' } }
    catch { $Check.Detail = $_.Exception.Message; 'UNKNOWN' }
}

function Write-State {
    param([string]$State, [string]$Title, [string]$Detail)
    $colors = @{ 'ON' = 'Green'; 'TURNED ON' = 'Green'; 'OFF' = 'Red'; 'FAILED' = 'Red'; 'UNKNOWN' = 'Yellow' }
    $color = if ($colors.ContainsKey($State)) { $colors[$State] } else { 'Cyan' }
    Write-Host ('  {0,-13} ' -f $State) -ForegroundColor $color -NoNewline
    Write-Host $Title
    if ($Detail) { Write-Host ('                {0}' -f $Detail) -ForegroundColor DarkGray }
}

# Things this script never changes but you should recognise. Shows names only (a webhook address can hold a secret).
function Show-LookOver {
    param($Ctx)
    Write-Host ''
    Write-Host 'Look these over (nothing here is changed). Each one should be something you recognise:' -ForegroundColor Cyan
    $items = [ordered]@{
        'Deploy keys (each lets another computer push to this repository)' = {
            param($c) @(Get-Json "repos/$($c.Repo)/keys") | Where-Object { $_ } | ForEach-Object { $_.title }
        }
        'Webhooks (send this repository''s events to other websites)'      = {
            param($c) @(Get-Json "repos/$($c.Repo)/hooks") | Where-Object { $_ } | ForEach-Object {
                try { ([uri]$_.config.url).Host } catch { '(an address that could not be read)' }
            }
        }
        'People with direct access besides you'                             = {
            param($c) @(Get-Json "repos/$($c.Repo)/collaborators?affiliation=direct&per_page=100") |
                Where-Object { $_ -and $_.login -ne $c.OwnerLogin } | ForEach-Object { "$($_.login) ($($_.role_name))" }
        }
        'Actions secrets (passwords stored for workflows)'                  = {
            param($c) @((Get-Json "repos/$($c.Repo)/actions/secrets?per_page=100").secrets) | Where-Object { $_ } | ForEach-Object { $_.name }
        }
    }
    foreach ($title in $items.Keys) {
        try {
            $look = $items[$title]
            $names = @(& $look $Ctx)
            if ($names.Count -eq 0) { Write-Host ('  none     {0}' -f $title) -ForegroundColor Green }
            else {
                Write-Host ('  {0,-8} {1}' -f $names.Count, $title) -ForegroundColor Yellow
                foreach ($name in $names) { Write-Host "           - $name" -ForegroundColor DarkGray }
            }
        }
        catch { Write-Host ('  ?        {0}: could not look ({1})' -f $title, $_.Exception.Message) -ForegroundColor Yellow }
    }
}

function Invoke-SecurityCheck {
    param([Parameter(Mandatory)][string]$Repo, [Parameter(Mandatory)][bool]$Apply)

    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw "The GitHub CLI (gh) isn't installed. Install it from https://cli.github.com, then run: gh auth login"
    }
    $r = Invoke-Gh -Method GET -Path "repos/$Repo"
    if (-not $r.Ok) {
        throw "Couldn't read $Repo from GitHub: $($r.Message) (HTTP $($r.Status)). Are you signed in as the owner? Run: gh auth login"
    }
    $info = $r.Data
    if (-not (Get-Prop $info 'permissions.admin')) {
        throw "Your GitHub sign-in can't change settings on $Repo (it needs admin rights). Run: gh auth login"
    }
    $isPublic = -not (Get-Prop $info 'private')
    $ownerLogin = Get-Prop $info 'owner.login'
    $ownerId = if ((Get-Prop $info 'owner.type') -eq 'User') { Get-Prop $info 'owner.id' } else { (Get-Json 'user').id }
    $ctx = [pscustomobject]@{ Repo = $Repo; Info = $info; OwnerId = [int64]$ownerId; OwnerLogin = $ownerLogin }

    Write-Host ''
    Write-Host "GitHub security check for $Repo ($(if ($isPublic) { 'public' } else { 'private' }))" -ForegroundColor Cyan
    if ($WhatIfPreference) { Write-Host 'Preview only: showing what would be sent to GitHub. Nothing is changed.' -ForegroundColor Cyan }
    elseif ($Apply) { Write-Host 'Switching on whatever is missing.' -ForegroundColor Cyan }
    else { Write-Host 'Looking only. Nothing is changed.' -ForegroundColor Cyan }
    Write-Host ''

    $checks = @(Get-Checks)
    foreach ($check in $checks) {
        if ($check.Public -and -not $isPublic) {
            $check.State = 'LATER'
            $check.Detail = "GitHub's free plan only allows this on a public repository. Run this again right after you make it public."
            Write-State $check.State $check.Title $check.Detail
            continue
        }

        $check.State = Get-State $check $ctx
        if ($check.State -eq 'OFF' -and $Apply -and $check.Fix) {
            try {
                $null = & $check.Fix $ctx
                if ($WhatIfPreference) { $check.State = 'WOULD TURN ON' }
                else {
                    $ctx.Info = Get-Json "repos/$Repo"
                    $after = Get-State $check $ctx
                    if ($after -eq 'ON') { $check.State = 'TURNED ON' }
                    else {
                        $check.State = 'FAILED'
                        $check.Detail = 'GitHub accepted the request, but it still shows as off.'
                    }
                }
            }
            catch {
                $check.State = 'FAILED'
                $check.Detail = $_.Exception.Message
            }
        }
        if ($check.State -eq 'FAILED') { $check.Detail = "$($check.Detail) You can do it by hand: $($check.Where)." }
        Write-State $check.State $check.Title $check.Detail
    }

    Show-LookOver $ctx

    $notOn = 'OFF', 'UNKNOWN', 'FAILED'
    $problems = @($checks | Where-Object { -not $_.Optional -and $_.State -in $notOn })
    $niceToHave = @($checks | Where-Object { $_.Optional -and $_.State -in $notOn })
    $later = @($checks | Where-Object { $_.State -eq 'LATER' })
    Write-Host ''
    if ($problems.Count -eq 0 -and $later.Count -eq 0) {
        if ($niceToHave.Count -eq 0) { Write-Host 'Everything this script looks after is on.' -ForegroundColor Green }
        else { Write-Host 'Everything that matters is on.' -ForegroundColor Green }
    }
    $fixable = @($problems | Where-Object { $_.State -eq 'OFF' -and $_.Fix })
    if ($fixable.Count -gt 0 -and -not $Apply) {
        Write-Host "$($fixable.Count) protection(s) are off. To switch them on, run:  pwsh build\github-security.ps1 -Apply" -ForegroundColor Red
    }
    foreach ($check in @($problems | Where-Object { $_.State -eq 'OFF' -and -not $_.Fix })) {
        Write-Host "A script can't do this one. By hand: $($check.Title)  ->  $($check.Where)" -ForegroundColor Yellow
    }
    $unknown = @($problems | Where-Object { $_.State -eq 'UNKNOWN' })
    if ($unknown.Count -gt 0) {
        Write-Host "Couldn't check $($unknown.Count) protection(s) (see the notes above). Run this again, or look by hand." -ForegroundColor Yellow
    }
    foreach ($check in $niceToHave) {
        Write-Host "Optional, and still off: $($check.Title)  ->  $($check.Where)" -ForegroundColor Yellow
    }
    if ($later.Count -gt 0) {
        Write-Host "$($later.Count) protection(s) have to wait until the repository is public. Run this again right after you make it public." -ForegroundColor Cyan
    }
    if ($problems.Count -gt 0) { return 1 }
    0
}

# Dot-sourcing this file (for testing) only defines the functions above.
if ($MyInvocation.InvocationName -eq '.') { return }

$result = @(Invoke-SecurityCheck -Repo $Repo -Apply ([bool]($Apply -or $WhatIfPreference)))
if ($WhatIfPreference) { exit 0 }
exit ([int]($result | Select-Object -Last 1))
