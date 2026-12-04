<#
.SYNOPSIS
    Creates and deploys the Azure side of the Stream Studio cloud library in your own subscription.
.DESCRIPTION
    Makes a locally redundant storage account with a private container, an Entra app registration that exposes
    the Library.ReadWrite permission, and a Function app (managed identity, no storage keys) that holds the
    library's 1 TB rule. Deploys the broker and prints one setup code for Stream Studio's Cloud library page.
    Needs the .NET 10 SDK, Azure CLI (az), Azure Functions Core Tools (func) and a signed-in `az login`.
.EXAMPLE
    pwsh build/azure-cloud-library.ps1 -Name sscreatorlib -Location westus3
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9]{3,18}$')][string]$Name,
    [Parameter(Mandatory)][string]$Location,
    [string]$ResourceGroup = "rg-$Name"
)

$ErrorActionPreference = 'Stop'
function Az { $out = & az @args; if ($LASTEXITCODE -ne 0) { throw "az $($args[0..1] -join ' ') failed" }; $out }

foreach ($command in 'az', 'func', 'dotnet')
{
    if (-not (Get-Command $command -ErrorAction SilentlyContinue))
    {
        throw "Install $command before running this setup. See the Cloud library section in MANUAL.md."
    }
}

$account = Az account show | ConvertFrom-Json
$tenantId = $account.tenantId
$subscriptionId = $account.id
$owner = (Az ad signed-in-user show | ConvertFrom-Json).id
$storage = "${Name}data"
$functionApp = "${Name}-broker"

Az group create -n $ResourceGroup -l $Location -o none

# Storage: LRS, private, no shared-key access, HTTPS only.
Az storage account create -n $storage -g $ResourceGroup -l $Location --sku Standard_LRS --kind StorageV2 `
    --allow-blob-public-access false --allow-shared-key-access false --min-tls-version TLS1_2 --https-only true -o none
Az storage container create --account-name $storage -n creator-library --auth-mode login --public-access off -o none

# Abandoned, never-completed uploads are cleaned up after 3 days.
$policy = @{ rules = @(@{
    name = 'abandoned-uploads'; enabled = $true; type = 'Lifecycle'
    definition = @{
        filters = @{ blobTypes = @('blockBlob'); prefixMatch = @('creator-library/pending/') }
        actions = @{ baseBlob = @{ delete = @{ daysAfterModificationGreaterThan = 3 } } }
    }
}) } | ConvertTo-Json -Depth 10 -Compress
$policyFile = New-TemporaryFile
try
{
    Set-Content $policyFile $policy
    Az storage account management-policy create --account-name $storage -g $ResourceGroup --policy "@$policyFile" -o none
}
finally { Remove-Item $policyFile -ErrorAction SilentlyContinue }

# App registration: single tenant, exposes api://<clientId>/Library.ReadWrite, no secrets.
$clientId = Az ad app create --display-name "Stream Studio cloud library" --sign-in-audience AzureADMyOrg `
    --public-client-redirect-uris "http://localhost" --query appId -o tsv
$scopeId = [guid]::NewGuid().ToString()
$api = @{ oauth2PermissionScopes = @(@{
    id = $scopeId; type = 'User'; isEnabled = $true; value = 'Library.ReadWrite'
    adminConsentDisplayName = 'Use your Stream Studio cloud library'
    adminConsentDescription = 'Lets Stream Studio send and fetch your library files.'
    userConsentDisplayName = 'Use your Stream Studio cloud library'
    userConsentDescription = 'Lets Stream Studio send and fetch your library files.'
}) ; requestedAccessTokenVersion = 2 }
$body = @{ identifierUris = @("api://$clientId"); api = $api } | ConvertTo-Json -Depth 10 -Compress
$bodyFile = New-TemporaryFile
try
{
    Set-Content $bodyFile $body
    Az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications(appId='$clientId')" --headers 'Content-Type=application/json' --body "@$bodyFile" -o none
}
finally { Remove-Item $bodyFile -ErrorAction SilentlyContinue }

# Function app on Flex/consumption with a managed identity.
$plan = Az functionapp create -n $functionApp -g $ResourceGroup --storage-account $storage --consumption-plan-location $Location `
    --runtime dotnet-isolated --runtime-version 10 --functions-version 4 --os-type Windows --assign-identity '[system]' -o json | ConvertFrom-Json
$principal = $plan.identity.principalId
$scope = "/subscriptions/$subscriptionId/resourceGroups/$ResourceGroup/providers/Microsoft.Storage/storageAccounts/$storage"
foreach ($role in 'Storage Blob Data Contributor', 'Storage Blob Delegator')
{
    Az role assignment create --assignee-object-id $principal --assignee-principal-type ServicePrincipal --role $role --scope $scope -o none
}

Az functionapp config appsettings set -n $functionApp -g $ResourceGroup -o none --settings `
    "LIBRARY_TENANT_ID=$tenantId" "LIBRARY_CLIENT_ID=$clientId" "LIBRARY_OWNER_OBJECT_ID=$owner" "LIBRARY_STORAGE_ACCOUNT=$storage"
Az functionapp update -n $functionApp -g $ResourceGroup --set httpsOnly=true -o none

Write-Host 'Deploying the Stream Studio cloud library...'
$project = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\StreamStudio.CloudLibrary'
Push-Location $project
try
{
    & func azure functionapp publish $functionApp
    if ($LASTEXITCODE -ne 0) { throw "The cloud library could not be deployed to $functionApp" }
}
finally
{
    Pop-Location
}

$serviceAddress = "https://$((Az functionapp show -n $functionApp -g $ResourceGroup --query defaultHostName -o tsv).Trim())"
$setupJson = @{
    version = 1
    tenantId = $tenantId
    clientId = $clientId
    serviceAddress = $serviceAddress
} | ConvertTo-Json -Compress
$setupCode = 'streamstudio-cloud-v1:' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($setupJson)).
    TrimEnd('=').Replace('+', '-').Replace('/', '_')
$copied = $false
if (Get-Command Set-Clipboard -ErrorAction SilentlyContinue)
{
    try
    {
        Set-Clipboard -Value $setupCode
        $copied = $true
    }
    catch
    {
        Write-Warning 'The clipboard was unavailable. Copy the setup code printed below.'
    }
}

Write-Host ''
Write-Host 'Your cloud library is ready.'
Write-Host "Setup code: $setupCode"
if ($copied) { Write-Host 'The setup code was copied to your clipboard.' }
Write-Host 'Open Stream Studio > Cloud library, press Paste code, then Connect library.'
Write-Host ''
Write-Host 'Older versions can use these details:'
Write-Host "  Directory ID:    $tenantId"
Write-Host "  App ID:          $clientId"
Write-Host "  Library address: $serviceAddress"
Write-Host ''
Write-Host 'First sign-in may ask you to approve the app once. Only your own account can use the library.'
