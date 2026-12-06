param(
    [Parameter(Mandatory)][guid]$DiskId,
    [string]$RuntimeFile = (Join-Path (Split-Path $PSScriptRoot -Parent) 'config-secret\runtime.json'),
    [string]$VnetConnection = 'jjsandbox-trip',
    [string]$StorageAccount = 'tripfiv6psfk5vqje',
    [string]$Subscription = '80214fc0-7aff-43b6-bbff-cf81a36cbb10',
    [string]$ResourceGroup = 'rg-jjsandbox',
    [string]$SandboxGroup = 'jjsandbox-gr1',
    [string]$Region = 'swedencentral',
    [string]$Cpu = '1000m',
    [string]$Memory = '2048Mi',
    # Stopped (not deleted) after the new sandbox is healthy, so it stays available for rollback.
    [guid]$ReplaceSandboxId,
    # Default Allow keeps the Hermes web toolset working; Deny blocks Azure control planes from the agent.
    [string[]]$EgressDeny = @('management.azure.com:Deny', '*.azuredevcompute.io:Deny'),
    [switch]$SkipEgressPolicy,
    # Reuse the runtime secrets of a running sandbox (read in memory via exec) instead of RuntimeFile.
    [guid]$SecretsFromSandboxId
)

$ErrorActionPreference = 'Stop'
$env:ACA_SUBSCRIPTION = $Subscription
$env:ACA_RESOURCE_GROUP = $ResourceGroup
$env:ACA_SANDBOX_GROUP = $SandboxGroup
$env:ACA_REGION = $Region
if ($SecretsFromSandboxId) {
    $values = -split ((aca sandbox exec --id $SecretsFromSandboxId -c 'echo $TRIP_API_KEY $TRIP_COPILOT_TOKEN' 2>$null) -join ' ')
    $runtime = [pscustomobject]@{ TRIP_API_KEY = $values[0]; COPILOT_GITHUB_TOKEN = $values[1] }
    $values = $null
} else {
    $runtime = Get-Content -LiteralPath $RuntimeFile -Raw | ConvertFrom-Json
}
foreach ($name in @('COPILOT_GITHUB_TOKEN', 'TRIP_API_KEY')) {
    if ($runtime.$name -isnot [string] -or $runtime.$name.Length -lt 32) {
        throw "Missing or invalid deployment setting: $name"
    }
}
try {
    # Keep deployment credentials in memory, never in argv, files or console output.
    $manifest = @{
        sourcesRef = @{ diskImage = @{ id = $DiskId.ToString() } }
        # ACA Sandboxes run the entrypoint once; the supervisor restarts the API and cleans orphaned gateways.
        entrypoint = @('/app/trip-supervisor.sh')
        cmd = @()
        customerVnetConnectionName = $VnetConnection
        resources = @{ cpu = $Cpu; memory = $Memory }
        environment = @{
            AZURE_STORAGE_ACCOUNT_NAME = $StorageAccount
            TRIP_LOG_DIR = '/opt/data/logs'
            TRIP_API_KEY = $runtime.TRIP_API_KEY
            TRIP_COPILOT_TOKEN = $runtime.COPILOT_GITHUB_TOKEN
        }
        labels = @{ app = 'hermes-trip'; runtime = 'dotnet'; network = $VnetConnection }
        lifecycle = @{ autoSuspendPolicy = @{ enabled = $false; interval = 3600 } }
    }
    $accessToken = az account get-access-token --subscription $Subscription `
        --scope https://dynamicsessions.io/.default --query accessToken -o tsv
    if ($LASTEXITCODE -ne 0) { throw 'Azure authentication failed.' }
    $headers = @{ Authorization = ('Bearer ' + $accessToken.Trim()) }
    $endpoint = "https://management.$Region.azuredevcompute.io/subscriptions/$Subscription/resourceGroups/$ResourceGroup/sandboxGroups/$SandboxGroup/sandboxes"
    $response = Invoke-RestMethod "$endpoint`?api-version=2026-02-01-preview" `
        -Method Put -Headers $headers -ContentType 'application/json' `
        -Body ($manifest | ConvertTo-Json -Depth 8 -Compress) -TimeoutSec 120
    $manifest = $null
    if (-not $response.id) { throw 'Sandbox create returned no instance ID.' }
    $id = [guid]$response.id
    Write-Output "Created sandbox: $id"
    $deadline = [DateTime]::UtcNow.AddMinutes(5)
    do {
        $state = Invoke-RestMethod "$endpoint/$id`?api-version=2026-02-01-preview" -Headers $headers -TimeoutSec 30
        if ($state.state -in @('Failed', 'Deleted') -or [DateTime]::UtcNow -gt $deadline) {
            throw "Sandbox $id failed readiness: $($state.state)"
        }
        if ($state.state -ne 'Running') { Start-Sleep -Seconds 5 }
    } while ($state.state -ne 'Running')

    # Hermes readiness plus storage initialization can take a few minutes after the VM is Running.
    $deadline = [DateTime]::UtcNow.AddMinutes(10)
    do {
        $code = aca sandbox exec --id $id -c 'curl -s -o /dev/null -w "%{http_code}" http://127.0.0.1:8080/healthz' 2>$null
        if ("$code".Trim() -eq '200') { break }
        if ([DateTime]::UtcNow -gt $deadline) { throw "Sandbox $id did not become healthy (last status: $code)." }
        Start-Sleep -Seconds 10
    } while ($true)
    Write-Output 'Internal health check passed.'

    aca sandbox port add --id $id --port 8080 --anonymous | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not expose port 8080.' }
    $url = (aca sandbox port list --id $id -o json | ConvertFrom-Json | Where-Object port -eq 8080).url
    if (-not $SkipEgressPolicy) {
        $rules = $EgressDeny | ForEach-Object { '--rule'; $_ }
        aca sandbox egress set --id $id --default Allow @rules | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not apply the egress policy.' }
    }
    $deadline = [DateTime]::UtcNow.AddMinutes(3)
    do {
        try { $health = Invoke-RestMethod "$url/healthz" -TimeoutSec 15 } catch { $health = $null }
        if ($health.status -eq 'ok') { break }
        if ([DateTime]::UtcNow -gt $deadline) { throw "Public endpoint $url is not healthy." }
        Start-Sleep -Seconds 5
    } while ($true)
    Write-Output "Public URL: $url"

    if ($ReplaceSandboxId -and $ReplaceSandboxId -ne $id) {
        aca sandbox stop --id $ReplaceSandboxId | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "New sandbox is healthy, but stopping $ReplaceSandboxId failed." }
        Write-Output "Stopped previous sandbox for rollback: $ReplaceSandboxId"
    }
} finally {
    $runtime = $null
    $manifest = $null
    $headers = $null
    $accessToken = $null
}