#requires -Version 7
<#
.SYNOPSIS
  Local end-to-end test of the generalized JJai Personal OneDrive MCP backend.
.DESCRIPTION
  Starts connectors/ in "local" mode (device-code sign-in, refresh token kept only in memory,
  listening on http://127.0.0.1:5080) with a random per-run API key, then checks:
    1. MCP without key                    -> 401 invalid_api_key
    2. MCP initialize + tools/list        -> jjai-onedrive with all 5 general tools
    3. MCP onedrive_list_items (root)     -> returns drive items
    4. MCP onedrive_upload_file (../bad)  -> isError invalid_path (no OneDrive write)
#>
param(
    [Parameter(Mandatory)][guid]$OneDriveClientId,
    [int]$SignInTimeoutMinutes = 16
)

$ErrorActionPreference = 'Stop'
$connectors = Join-Path $PSScriptRoot '..\connectors' | Resolve-Path
$baseUrl = 'http://127.0.0.1:5080'

dotnet build $connectors --nologo -v q -clp:ErrorsOnly
if ($LASTEXITCODE) { throw 'Build failed' }

function Invoke-Mcp([string]$Method, [hashtable]$Params, [string]$Key) {
    $headers = @{ Accept = 'application/json, text/event-stream'; 'MCP-Protocol-Version' = '2025-06-18' }
    if ($Key) { $headers['X-JJai-Upload-Key'] = $Key }
    $request = @{ jsonrpc = '2.0'; id = 1; method = $Method; params = $Params } | ConvertTo-Json -Depth 10 -Compress
    $response = Invoke-WebRequest "$baseUrl/mcp" -Method Post -Headers $headers -SkipHttpErrorCheck `
        -ContentType 'application/json' -Body $request -TimeoutSec 60
    $text = "$($response.Content)"
    $data = ($text -split "`n" | Where-Object { $_ -like 'data:*' } | ForEach-Object { $_.Substring(5).Trim() }) -join ''
    [pscustomobject]@{ Status = [int]$response.StatusCode; Body = ($data ? $data : $text) | ConvertFrom-Json -ErrorAction SilentlyContinue }
}

$keyBytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
$key = [Convert]::ToHexString($keyBytes).ToLowerInvariant()
$previousKey = $env:PDF_UPLOAD_API_KEY
$previousLogLevel = $env:Logging__LogLevel__Default
$env:PDF_UPLOAD_API_KEY = $key
$env:Logging__LogLevel__Default = 'Warning'
$server = $null
$results = [Collections.Generic.List[object]]::new()
try {
    $server = Start-Process dotnet -ArgumentList @('bin\Debug\net10.0\JJai.PdfUpload.dll', 'local', $OneDriveClientId) `
        -WorkingDirectory $connectors -NoNewWindow -PassThru
    $env:PDF_UPLOAD_API_KEY = $previousKey
    $env:Logging__LogLevel__Default = $previousLogLevel

    Write-Host 'Waiting for OneDrive device-code sign-in and local server start...'
    $deadline = (Get-Date).AddMinutes($SignInTimeoutMinutes)
    $ready = $false
    while (-not $ready -and (Get-Date) -lt $deadline -and -not $server.HasExited) {
        Start-Sleep -Seconds 3
        try { $ready = [int](Invoke-WebRequest "$baseUrl/healthz" -TimeoutSec 5 -SkipHttpErrorCheck).StatusCode -eq 204 } catch { }
    }
    if (-not $ready) { throw 'Local backend did not start (sign-in failed, timed out or the process exited)' }

    $init = @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'jjai-local-test'; version = '1.0' } }
    $noKey = Invoke-Mcp 'initialize' $init $null
    $results.Add([pscustomobject]@{ Check = 'MCP without key'; Expected = 401; Actual = $noKey.Status
        Passed = $noKey.Status -eq 401 -and $noKey.Body.error -eq 'invalid_api_key'; Detail = $noKey.Body.error })

    $serverName = (Invoke-Mcp 'initialize' $init $key).Body.result.serverInfo.name
    $tools = @((Invoke-Mcp 'tools/list' @{} $key).Body.result.tools.name)
    $expectedTools = @('onedrive_list_items', 'onedrive_create_folder', 'onedrive_download_file', 'onedrive_upload_file', 'onedrive_search_files')
    $allPresent = ($expectedTools | Where-Object { $_ -notin $tools }).Count -eq 0
    $results.Add([pscustomobject]@{ Check = 'MCP initialize + tools/list'; Expected = $expectedTools -join ','
        Actual = $tools -join ','; Passed = $serverName -eq 'jjai-onedrive' -and $allPresent; Detail = "server=$serverName" })

    $listRes = (Invoke-Mcp 'tools/call' @{ name = 'onedrive_list_items'; arguments = @{ top = 5 } } $key).Body.result
    $results.Add([pscustomobject]@{ Check = 'MCP onedrive_list_items (root)'; Expected = 'isError=False'
        Actual = "isError=$($listRes.isError)"; Passed = -not $listRes.isError; Detail = '' })

    $denied = (Invoke-Mcp 'tools/call' @{ name = 'onedrive_upload_file'; arguments = @{ path = '../probe.txt'; contentText = 'probe' } } $key).Body.result
    $results.Add([pscustomobject]@{ Check = 'MCP onedrive_upload_file invalid_path'; Expected = 'isError invalid_path'
        Actual = "isError=$($denied.isError)"; Passed = $denied.isError -and $denied.content[0].text -like '*invalid_path*'
        Detail = $denied.content[0].text })
}
finally {
    $env:PDF_UPLOAD_API_KEY = $previousKey
    $env:Logging__LogLevel__Default = $previousLogLevel
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id }
}

$results | Format-Table -AutoSize -Wrap | Out-String -Width 200 | Write-Host
if ($results.Count -ne 4 -or ($results | Where-Object { -not $_.Passed })) { throw 'Local OneDrive MCP test failed' }
Write-Host 'Local OneDrive MCP test passed.'
