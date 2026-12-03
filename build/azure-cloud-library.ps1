<#
.SYNOPSIS
    Creates the Azure side of the Stream Studio cloud library in your own subscription.
.DESCRIPTION
    Makes a locally redundant storage account with a private container, an Entra app registration that exposes
    the Library.ReadWrite permission, and a Function app (managed identity, no storage keys) that holds the
    library's 1 TB rule. Prints the three values to paste into Stream Studio's Cloud library page.
    Needs the Azure CLI (az), Azure Functions Core Tools (func) and a signed-in `az login`.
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

Write-Host ''
Write-Host 'Deploy the broker next:  func azure functionapp publish' $functionApp '(from src\StreamStudio.CloudLibrary)'
Write-Host ''
Write-Host 'Paste these into Stream Studio > Cloud library:'
Write-Host "  Directory ID:    $tenantId"
Write-Host "  App ID:          $clientId"
Write-Host "  Library address: https://$((Az functionapp show -n $functionApp -g $ResourceGroup --query defaultHostName -o tsv))"
Write-Host ''
Write-Host 'First sign-in may ask you to approve the app once. Only your own account can use the library.'
