#Requires -Version 7.4
<#
.SYNOPSIS
  Builds and deploys the JJai PDF upload backend (REST + MCP) to its ACA Consumption app.
.DESCRIPTION
  Reuses the parameters of the last pdf-upload.bicep deployment, publishes a new image to the private ACR
  and redeploys the Bicep with the image tag and a pinned Key Vault version of the API key.
  -RotateKey generates a new 32-byte key, stores it as a new Key Vault version through ARM and, after the
  backend runs with it, in the connection of the MCP connector (Connector Namespace) that JJai's sandbox uses.
  The key is never printed.
  Verification never uploads a file: it expects 401 without the key and, with a rotated key in memory,
  MCP initialize/tools/list and upload_pdf to an unapproved folder rejected as unknown_folder. The same
  checks then run through the MCP connector with the operator's identity.
#>
[CmdletBinding()]
param(
    [string]$Subscription = '80214fc0-7aff-43b6-bbff-cf81a36cbb10',
    [string]$ResourceGroup = 'rg-jjsandbox',
    [string]$Deployment = 'jjai-pdf-app-gwc',
    [string]$ImageTag = "pdf-mcp-$(Get-Date -Format 'yyyyMMdd-HHmm')",
    [switch]$RotateKey,
    [string]$ConnectorNamespace = 'jjsandbox-gr1-connectors-map-egg',
    [string]$McpServerConfig = 'jjai-pdf'
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Join-Path $PSScriptRoot '..'
$template = Join-Path $PSScriptRoot 'pdf-upload.bicep'

$previous = az deployment group show --subscription $Subscription -g $ResourceGroup -n $Deployment -o json | ConvertFrom-Json
$p = $previous.properties.parameters
$registry = $previous.properties.outputs.registryName.value
$vaultName = $previous.properties.outputs.vaultName.value
if (-not $registry -or -not $vaultName -or -not $p.oneDriveClientId.value) { throw "Deployment $Deployment is not a pdf-upload.bicep app deployment." }
$vaultId = "/subscriptions/$Subscription/resourceGroups/$ResourceGroup/providers/Microsoft.KeyVault/vaults/$vaultName"

# The MCP connector must forward to this backend; its connection holds the key.
$arm = 'https://management.azure.com'
$gatewayApi = 'api-version=2026-05-01-preview'
$namespace = "$arm/subscriptions/$Subscription/resourceGroups/$ResourceGroup/providers/Microsoft.Web/connectorGateways/$ConnectorNamespace"
$armHeaders = @{ Authorization = "Bearer $(az account get-access-token --subscription $Subscription --resource $arm --query accessToken -o tsv)" }
$mcpConfig = Invoke-RestMethod "$namespace/mcpServerConfigs/${McpServerConfig}?$gatewayApi" -Headers $armHeaders
$connectionUri = "$namespace/connections/$($mcpConfig.properties.connectors[0].connectionName)"
$connection = Invoke-RestMethod "${connectionUri}?$gatewayApi" -Headers $armHeaders
$connector = Invoke-RestMethod "$namespace/$($connection.properties.connectorName)?$gatewayApi" -Headers $armHeaders
$parameterSet = $connection.properties.parameterValueSet.name
$keyParameter = @(($connector.properties.connectionParameterSets.values | Where-Object name -eq $parameterSet).parameters.PSObject.Properties.Name)
$expectedUrl = "https://$($previous.properties.outputs.uploadHost.value)/mcp"
if (@($mcpConfig.properties.connectors).Count -ne 1 -or $connector.properties.mcpServerUrl -ne $expectedUrl -or $keyParameter.Count -ne 1) {
    throw "MCP connector $McpServerConfig does not forward to $expectedUrl with a single API-key parameter."
}

$key = $null
if ($RotateKey) {
    $key = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
    # ARM child resource: needs no access to the firewalled Key Vault data plane. Body stays in memory.
    $saved = Invoke-RestMethod -Method Put -Uri "https://management.azure.com$vaultId/secrets/pdf-upload-api-key?api-version=2023-07-01" `
        -Headers $armHeaders -ContentType 'application/json' `
        -Body (@{ properties = @{ value = $key; contentType = 'JJai PDF upload API key' } } | ConvertTo-Json -Compress)
    $version = ($saved.properties.secretUriWithVersion -split '/')[-1]
    if ($version -notmatch '^[0-9a-f]{32}$') { throw 'Key Vault did not return a secret version.' }
    Write-Host "API key rotated: Key Vault version $version. The MCP connector gets it after the backend deployment."
} else {
    $current = az containerapp show --subscription $Subscription -g $ResourceGroup -n jjai-pdf-upload `
        --query "properties.configuration.secrets[?name=='upload-key'].keyVaultUrl | [0]" -o tsv
    $version = ($current -split '/')[-1]
    if ($version -notmatch '^[0-9a-f]{32}$') { throw 'The app does not pin a Key Vault version; use -RotateKey.' }
}

az acr build --subscription $Subscription --registry $registry --image "jjai-pdf-upload:$ImageTag" (Join-Path $root 'connectors') --no-logs -o none
# az.cmd mangles inline JSON from PowerShell; the parameter file holds no secrets (IDs and a version only).
$parameters = New-TemporaryFile
try {
    @{
        '$schema' = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters = @{
            location = @{ value = $p.location.value }
            oneDriveClientId = @{ value = $p.oneDriveClientId.value }
            approvedFolders = @{ value = $p.approvedFolders.value }
            acaLocation = @{ value = $p.acaLocation.value }
            imageTag = @{ value = $ImageTag }
            apiKeySecretVersion = @{ value = $version }
        }
    } | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $parameters -Encoding utf8NoBOM
    az deployment group create --subscription $Subscription -g $ResourceGroup -n $Deployment -f $template -p "@$($parameters.FullName)" -o none
} finally {
    Remove-Item -LiteralPath $parameters
}
$uploadHost = az deployment group show --subscription $Subscription -g $ResourceGroup -n $Deployment --query properties.outputs.uploadHost.value -o tsv
$base = "https://$uploadHost"

function Invoke-Mcp([string]$Method, [hashtable]$Params, [hashtable]$Auth, [string]$Url = "$base/mcp") {
    $headers = @{ Accept = 'application/json, text/event-stream'; 'MCP-Protocol-Version' = '2025-06-18' } + $Auth
    $request = @{ jsonrpc = '2.0'; id = 1; method = $Method; params = $Params } | ConvertTo-Json -Depth 10 -Compress
    $response = Invoke-WebRequest $Url -Method Post -Headers $headers -SkipHttpErrorCheck -ContentType 'application/json' -Body $request -TimeoutSec 90
    $text = "$($response.Content)"
    $data = ($text -split "`n" | Where-Object { $_ -like 'data:*' } | ForEach-Object { $_.Substring(5).Trim() }) -join ''
    [pscustomobject]@{ Status = [int]$response.StatusCode; Body = ($data ? $data : $text) | ConvertFrom-Json -ErrorAction SilentlyContinue }
}
# No OneDrive write: an invalid path traversal is rejected before any Graph call.
function Test-Mcp([hashtable]$Auth, [string]$Url) {
    $expectedTools = @('onedrive_list_items', 'onedrive_create_folder', 'onedrive_download_file', 'onedrive_upload_file', 'onedrive_search_files')
    for ($attempt = 1; $attempt -le 12; $attempt++) {
        $name = (Invoke-Mcp 'initialize' $init $Auth $Url).Body.result.serverInfo.name
        $tools = @((Invoke-Mcp 'tools/list' @{} $Auth $Url).Body.result.tools.name)
        $denied = (Invoke-Mcp 'tools/call' @{ name = 'onedrive_upload_file'; arguments = @{ path = '../probe.txt'; contentText = 'probe' } } $Auth $Url).Body.result
        $hasAll = ($expectedTools | Where-Object { $_ -notin $tools }).Count -eq 0
        if ($name -eq 'jjai-onedrive' -and $hasAll -and $denied.isError -and $denied.content[0].text -like '*invalid_path*') { return $tools }
        Start-Sleep 10
    }
    throw "MCP verification failed for $Url."
}

$health = 0
for ($i = 0; $i -lt 20 -and $health -ne 204; $i++) {
    try { $health = [int](Invoke-WebRequest "$base/healthz" -SkipHttpErrorCheck -TimeoutSec 60).StatusCode } catch { Start-Sleep 6 }
}
if ($health -ne 204) { throw "$base/healthz did not return 204." }
$init = @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'jjai-deploy-check'; version = '1.0' } }
$unauthenticated = Invoke-Mcp 'initialize' $init @{}
if ($unauthenticated.Status -ne 401) { throw "MCP without key returned $($unauthenticated.Status), expected 401." }
if ($key) {
    # The previous revision can still serve a few requests with the old key right after the deployment.
    $tools = Test-Mcp @{ 'X-JJai-Upload-Key' = $key } "$base/mcp"
    Write-Host "Backend MCP verified: $($tools -join ', ')."
    # Until this PUT, JJai's uploads fail with the old key. Access policies are child resources and stay.
    $body = @{ properties = @{
        displayName = $connection.properties.displayName
        connectorName = $connection.properties.connectorName
        parameterValueSet = @{ name = $parameterSet; values = @{ $keyParameter[0] = @{ value = $key } } }
    } } | ConvertTo-Json -Depth 8 -Compress
    $updated = Invoke-RestMethod -Method Put -Uri "${connectionUri}?$gatewayApi" -Headers $armHeaders -ContentType 'application/json' -Body $body
    $body = $null
    if ($updated.properties.overallStatus -ne 'Connected') { throw "MCP connector connection is $($updated.properties.overallStatus)." }
}
$key = $null
# The operator needs an access policy on the connection (the portal creates one for the connector's creator).
$gatewayToken = az account get-access-token --subscription $Subscription --scope https://apihub.azure.com/.default --query accessToken -o tsv
$tools = Test-Mcp @{ Authorization = "Bearer $gatewayToken" } $mcpConfig.properties.mcpEndpointUrl
Write-Host "MCP connector $McpServerConfig verified: $($tools -join ', '); invalid path rejected without a OneDrive write."
Write-Output $mcpConfig.properties.mcpEndpointUrl
