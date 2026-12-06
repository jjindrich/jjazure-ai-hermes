param(
    [Parameter(Mandatory)][guid]$DiskId,
    # Local, Git-ignored file with the Open WebUI admin login; generated on first deploy.
    [string]$CredentialFile = (Join-Path (Split-Path $PSScriptRoot -Parent) 'config-secret\openwebui-admin.json'),
    [string]$AdminEmail = 'admin@example.com',
    # Reuse the Copilot credential of a running sandbox (read in memory via exec).
    [guid]$SecretsFromSandboxId,
    [string]$Subscription = '80214fc0-7aff-43b6-bbff-cf81a36cbb10',
    [string]$ResourceGroup = 'rg-jjsandbox',
    [string]$SandboxGroup = 'jjsandbox-gr1',
    [string]$Region = 'swedencentral',
    [string]$Cpu = '2000m',
    [string]$Memory = '4096Mi',
    # Stopped (not deleted) after the new sandbox is healthy, so it stays available for rollback.
    [guid]$ReplaceSandboxId,
    [string[]]$EgressDeny = @('management.azure.com:Deny', '*.azuredevcompute.io:Deny'),
    [switch]$SkipEgressPolicy
)

$ErrorActionPreference = 'Stop'
$env:ACA_SUBSCRIPTION = $Subscription
$env:ACA_RESOURCE_GROUP = $ResourceGroup
$env:ACA_SANDBOX_GROUP = $SandboxGroup
$env:ACA_REGION = $Region

function New-Secret([int]$Length) {
    $chars = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    $bytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes($Length)
    -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
}

if (-not (Test-Path -LiteralPath $CredentialFile)) {
    $dir = Split-Path $CredentialFile -Parent
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    [pscustomobject]@{ email = $AdminEmail; password = (New-Secret 24) } |
        ConvertTo-Json | Set-Content -LiteralPath $CredentialFile -Encoding utf8
    # Only the current user may read the credential file.
    icacls $CredentialFile /inheritance:r /grant:r "$($env:USERNAME):F" | Out-Null
    Write-Output "Generated Open WebUI admin credentials in $CredentialFile"
}
$admin = Get-Content -LiteralPath $CredentialFile -Raw | ConvertFrom-Json

if ($SecretsFromSandboxId) {
    $copilot = ((aca sandbox exec --id $SecretsFromSandboxId -c 'echo $TRIP_COPILOT_TOKEN' 2>$null) -join '').Trim()
} else {
    $copilot = $env:COPILOT_GITHUB_TOKEN
}
if ($copilot -isnot [string] -or $copilot.Length -lt 32) { throw 'Missing Copilot credential (use -SecretsFromSandboxId or COPILOT_GITHUB_TOKEN).' }

try {
    # Credentials stay in memory and the HTTPS request body, never in argv, files of the image or console output.
    $manifest = @{
        sourcesRef = @{ diskImage = @{ id = $DiskId.ToString() } }
        entrypoint = @('/app/start.sh')
        cmd = @()
        resources = @{ cpu = $Cpu; memory = $Memory }
        environment = @{
            TRIP_COPILOT_TOKEN = $copilot
            WEBUI_ADMIN_EMAIL = $admin.email
            WEBUI_ADMIN_PASSWORD = $admin.password
            WEBUI_ADMIN_NAME = 'Admin'
        }
        labels = @{ app = 'hermes-openwebui'; runtime = 'hermes+openwebui' }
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

    # Open WebUI downloads its embedding model on first start, so readiness can take several minutes.
    $deadline = [DateTime]::UtcNow.AddMinutes(15)
    do {
        $codes = aca sandbox exec --id $id -c 'curl -s -o /dev/null -w "%{http_code}" http://127.0.0.1:8642/health; echo -n " "; curl -s -o /dev/null -w "%{http_code}" http://127.0.0.1:8080/health' 2>$null
        if ("$codes".Trim() -eq '200 200') { break }
        if ([DateTime]::UtcNow -gt $deadline) { throw "Sandbox $id did not become healthy (Hermes/Open WebUI: $codes)." }
        Start-Sleep -Seconds 15
    } while ($true)
    Write-Output 'Internal health check passed (Hermes + Open WebUI).'

    # Only Open WebUI is exposed; it enforces its own login. Hermes stays on 127.0.0.1:8642.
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
        try { $health = Invoke-RestMethod "$url/health" -TimeoutSec 15 } catch { $health = $null }
        if ($health.status -eq $true) { break }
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
    $copilot = $null
    $admin = $null
    $manifest = $null
    $headers = $null
    $accessToken = $null
}
