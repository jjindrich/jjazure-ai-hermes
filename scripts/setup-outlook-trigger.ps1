#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Subscription = '80214fc0-7aff-43b6-bbff-cf81a36cbb10',
    [string]$ResourceGroup = 'rg-jjsandbox',
    [string]$Location = 'swedencentral',
    [string]$GroupName = 'jjsandbox-gr1',
    [string]$ConnectorNamespace = 'jjsandbox-gr1-connectors-map-egg',
    [string]$OutlookConnectionName = 'outlook-personal',
    [string]$TriggerConfigName = 'outlook-new-email',
    [string]$DeploymentName = 'jjaihermes-email-trigger',
    [Parameter(Mandatory)]
    [guid]$SandboxId,
    [int]$TriggerPort = 9121,
    [string]$EmailFolderPath = 'Inbox',
    [bool]$FetchOnlyWithAttachment = $false,
    [int]$PollIntervalMinutes = 60,
    [switch]$SkipConsentWait
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$gatewayApi = '2026-05-01-preview'
$sandboxApi = '2026-02-01-preview'
$bicepFile = Join-Path $PSScriptRoot 'email-trigger.bicep'

Write-Host "==> [1/4] Deploying Outlook.com connection, namespace RBAC, and trigger config via Bicep"
$deployJson = az deployment group create `
    --subscription $Subscription `
    --resource-group $ResourceGroup `
    --name $DeploymentName `
    --template-file $bicepFile `
    --parameters `
        groupName=$GroupName `
        location=$Location `
        connectorNamespace=$ConnectorNamespace `
        outlookConnectionName=$OutlookConnectionName `
        triggerConfigName=$TriggerConfigName `
        sandboxId=$SandboxId `
        triggerPort=$TriggerPort `
        emailFolderPath=$EmailFolderPath `
        fetchOnlyWithAttachment=$($FetchOnlyWithAttachment.ToString().ToLowerInvariant()) `
        pollIntervalMinutes=$PollIntervalMinutes `
    --query properties.outputs `
    -o json
$outputs = $deployJson | ConvertFrom-Json -AsHashtable
$nsPrincipalId = $outputs.connectorNamespacePrincipalId.value
$tenantId = $outputs.tenantId.value
$callbackUrl = $outputs.triggerCallbackUrl.value
if (-not $nsPrincipalId -or -not $tenantId) { throw 'Bicep outputs missing namespace principalId or tenantId.' }
Write-Host "    Namespace MI: $nsPrincipalId (tenant $tenantId)"
Write-Host "    Callback URL: $callbackUrl"

Write-Host "==> [2/4] Configuring sandbox ports (9120 anonymous UI + $TriggerPort Entra-restricted trigger)"
$dpToken = az account get-access-token --subscription $Subscription --resource 'https://dynamicsessions.io' --query accessToken -o tsv
$sandboxUri = "https://management.$Location.azuredevcompute.io/subscriptions/$Subscription/resourceGroups/$ResourceGroup/sandboxGroups/$GroupName/sandboxes/$SandboxId`?api-version=$sandboxApi"
$sbxCurrent = Invoke-RestMethod -Method Get -Uri $sandboxUri -Headers @{ Authorization = "Bearer $dpToken" }
if ($sbxCurrent.state -eq 'Stopped') {
    Write-Host "    Sandbox is Stopped; resuming before updating ports..."
    $env:ACA_SUBSCRIPTION = $Subscription
    $env:ACA_RESOURCE_GROUP = $ResourceGroup
    $env:ACA_REGION = $Location
    aca sandbox resume --group $GroupName --id $SandboxId | Out-Null
}
$uiUrl = "https://$SandboxId--9120.$Location.adcproxy.io"
$triggerUrl = "https://$SandboxId--$TriggerPort.$Location.adcproxy.io"
$portsBody = @{
    ports = @(
        @{
            port           = 9120
            url            = $uiUrl
            protocol       = 'Http'
            activationMode = 'OnDemand'
            auth           = @{ anonymous = $true }
        }
        @{
            port           = $TriggerPort
            url            = $triggerUrl
            protocol       = 'Http'
            activationMode = 'OnDemand'
            auth           = @{
                anonymous = $false
                entraId   = @{
                    enabled   = $true
                    objectIds = @($nsPrincipalId)
                    tenantIds = @($tenantId)
                }
            }
        }
    )
} | ConvertTo-Json -Depth 10

$portsUri = "https://management.$Location.azuredevcompute.io/subscriptions/$Subscription/resourceGroups/$ResourceGroup/sandboxGroups/$GroupName/sandboxes/$SandboxId/ports?api-version=$sandboxApi"
Invoke-RestMethod -Method Put -Uri $portsUri -Headers @{
    Authorization = "Bearer $dpToken"
    'Content-Type' = 'application/json'
} -Body $portsBody | Out-Null

# Verify effective ports on the sandbox data plane.
$sandboxUri = "https://management.$Location.azuredevcompute.io/subscriptions/$Subscription/resourceGroups/$ResourceGroup/sandboxGroups/$GroupName/sandboxes/$SandboxId`?api-version=$sandboxApi"
$sbx = Invoke-RestMethod -Method Get -Uri $sandboxUri -Headers @{ Authorization = "Bearer $dpToken" }
$p9120 = @($sbx.ports | Where-Object port -eq 9120)
$pTrig = @($sbx.ports | Where-Object port -eq $TriggerPort)
if ($p9120.Count -ne 1 -or $pTrig.Count -ne 1 -or $pTrig[0].auth.anonymous -ne $false -or
    $pTrig[0].auth.entraId.enabled -ne $true -or ($nsPrincipalId -notin @($pTrig[0].auth.entraId.objectIds))) {
    throw "Sandbox port $TriggerPort Entra restriction verification failed."
}
Write-Host "    Verified ports: 9120 (UI, anonymous OnDemand) + $TriggerPort (trigger, Entra MI-only OnDemand)"

Write-Host "==> [3/4] Checking Outlook.com connection OAuth status ($OutlookConnectionName)"
$armToken = az account get-access-token --subscription $Subscription --resource 'https://management.azure.com' --query accessToken -o tsv
$connBase = "https://management.azure.com/subscriptions/$Subscription/resourceGroups/$ResourceGroup/providers/Microsoft.Web/connectorGateways/$ConnectorNamespace/connections/$OutlookConnectionName"
$conn = Invoke-RestMethod -Method Get -Uri "$connBase`?api-version=$gatewayApi" -Headers @{ Authorization = "Bearer $armToken" }
$status = [string]$conn.properties.overallStatus
Write-Host "    Connection status: $status"

if ($status -ne 'Connected') {
    Write-Host "==> [4/4] Generating personal Outlook.com OAuth consent link"
    $consentReq = @{
        parameters = @(
            @{
                parameterName = 'token'
                redirectUrl   = 'https://portal.azure.com'
            }
        )
    } | ConvertTo-Json -Depth 6
    $consentResp = Invoke-RestMethod -Method Post -Uri "$connBase/listConsentLinks?api-version=$gatewayApi" -Headers @{
        Authorization = "Bearer $armToken"
        'Content-Type' = 'application/json'
    } -Body $consentReq
    $link = $consentResp.value[0].link
    if (-not $link) { throw 'listConsentLinks returned no consent URL.' }
    Write-Host ''
    Write-Host 'Open this URL in your browser and sign in with your PERSONAL Outlook.com account:'
    Write-Host $link
    Write-Host ''
    if (-not $SkipConsentWait) {
        Write-Host 'Waiting up to 5 minutes for connection status to become Connected...'
        $deadline = (Get-Date).AddMinutes(5)
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 3
            $conn = Invoke-RestMethod -Method Get -Uri "$connBase`?api-version=$gatewayApi" -Headers @{ Authorization = "Bearer $armToken" }
            if ($conn.properties.overallStatus -eq 'Connected') {
                Write-Host "    Connection $OutlookConnectionName is now Connected."
                break
            }
        }
        if ($conn.properties.overallStatus -ne 'Connected') {
            Write-Warning "Connection $OutlookConnectionName is still '$($conn.properties.overallStatus)'. Complete consent in browser and re-run to verify."
        }
    }
} else {
    Write-Host "==> [4/4] Outlook.com connection is already Connected."
}

[pscustomobject]@{
    SandboxId       = "$SandboxId"
    UiUrl           = $uiUrl
    TriggerCallback = $callbackUrl
    Connection      = $OutlookConnectionName
    ConnectionState = $conn.properties.overallStatus
    TriggerConfig   = $TriggerConfigName
    PollMinutes     = $PollIntervalMinutes
}
