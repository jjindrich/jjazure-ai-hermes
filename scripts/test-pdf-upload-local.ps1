#requires -Version 7
<#
.SYNOPSIS
  Local end-to-end test of the JJai PDF upload backend against personal OneDrive.
.DESCRIPTION
  Starts connectors/ in "local" mode (device-code sign-in, refresh token kept only in memory,
  listening on http://127.0.0.1:5080) with a random per-run API key, then checks:
    1. request without key            -> 401 invalid_api_key
    2. unapproved folder alias        -> 400 unknown_folder (no OneDrive write)
    3. new test PDF to -Folder        -> 201, uploadedBy = JJai
    4. same file name again           -> 409 file_already_exists
    5-8. MCP endpoint /mcp: 401 without key, initialize + tools/list, list_pdf_folders,
         upload_pdf to an unapproved folder -> isError unknown_folder (no OneDrive write)
  Step 3 really creates a small test PDF in the approved OneDrive folder.
#>
param(
    [Parameter(Mandatory)][guid]$OneDriveClientId,
    [string]$Folder = 'elektrina',
    [int]$SignInTimeoutMinutes = 16
)

$ErrorActionPreference = 'Stop'
$connectors = Join-Path $PSScriptRoot '..\connectors' | Resolve-Path
$baseUrl = 'http://127.0.0.1:5080'

dotnet build $connectors --nologo -v q -clp:ErrorsOnly
if ($LASTEXITCODE) { throw 'Build failed' }

function New-TestPdf([string]$Line1, [string]$Line2) {
    $content = "BT /F1 16 Tf 72 760 Td ($Line1) Tj 0 -24 Td ($Line2) Tj ET"
    $objects = @(
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>',
        "<< /Length $($content.Length) >>`nstream`n$content`nendstream",
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>'
    )
    $pdf = [Text.StringBuilder]::new("%PDF-1.4`n")
    $offsets = foreach ($i in 0..($objects.Count - 1)) {
        $pdf.Length
        [void]$pdf.Append("$($i + 1) 0 obj`n$($objects[$i])`nendobj`n")
    }
    $xref = $pdf.Length
    [void]$pdf.Append("xref`n0 $($objects.Count + 1)`n0000000000 65535 f `n")
    foreach ($offset in $offsets) { [void]$pdf.Append(("{0:D10} 00000 n `n" -f $offset)) }
    [void]$pdf.Append("trailer`n<< /Size $($objects.Count + 1) /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n")
    [Text.Encoding]::ASCII.GetBytes($pdf.ToString())
}

function Invoke-Upload([hashtable]$Body, [string]$Key) {
    $headers = @{}
    if ($Key) { $headers['X-JJai-Upload-Key'] = $Key }
    $response = Invoke-WebRequest "$baseUrl/api/uploadPdf" -Method Post -Headers $headers -SkipHttpErrorCheck `
        -ContentType 'application/json' -Body ($Body | ConvertTo-Json -Compress) -TimeoutSec 60
    [pscustomobject]@{ Status = [int]$response.StatusCode; Body = $response.Content | ConvertFrom-Json }
}

# Stateless Streamable HTTP: the reply is either JSON or one SSE "data:" event.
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
# Only warnings and errors from the backend, so failures stay visible in the test output.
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

    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $filename = "JJai-test-$stamp.pdf"
    $pdf = [Convert]::ToBase64String((New-TestPdf "JJai test upload $stamp" 'Ulozil asistent JJai. -- JJai'))
    $upload = @{ folder = $Folder; filename = $filename; contentBase64 = $pdf }

    $checks = @(
        @{ Name = 'no API key'; Body = $upload; Key = $null; Status = 401; Error = 'invalid_api_key' },
        @{ Name = 'unapproved folder'; Body = @{ folder = 'neschvaleno'; filename = $filename; contentBase64 = $pdf }; Key = $key; Status = 400; Error = 'unknown_folder' },
        @{ Name = "upload $filename"; Body = $upload; Key = $key; Status = 201; Error = $null },
        @{ Name = 'duplicate name'; Body = $upload; Key = $key; Status = 409; Error = 'file_already_exists' }
    )
    foreach ($check in $checks) {
        $r = Invoke-Upload $check.Body $check.Key
        $ok = $r.Status -eq $check.Status -and ($check.Error ? $r.Body.error -eq $check.Error : $r.Body.uploadedBy -eq 'JJai')
        $results.Add([pscustomobject]@{
            Check = $check.Name; Expected = $check.Status; Actual = $r.Status; Passed = $ok
            Detail = $check.Error ? $r.Body.error : "uploadedBy=$($r.Body.uploadedBy) signed=$($r.Body.signed) webUrl=$($r.Body.webUrl)"
        })
    }

    $init = @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'jjai-local-test'; version = '1.0' } }
    $noKey = Invoke-Mcp 'initialize' $init $null
    $results.Add([pscustomobject]@{ Check = 'MCP without key'; Expected = 401; Actual = $noKey.Status
        Passed = $noKey.Status -eq 401 -and $noKey.Body.error -eq 'invalid_api_key'; Detail = $noKey.Body.error })
    $serverName = (Invoke-Mcp 'initialize' $init $key).Body.result.serverInfo.name
    $tools = @((Invoke-Mcp 'tools/list' @{} $key).Body.result.tools.name)
    $results.Add([pscustomobject]@{ Check = 'MCP initialize + tools/list'; Expected = 'upload_pdf,list_pdf_folders'
        Actual = $tools -join ','; Passed = $serverName -eq 'jjai-pdf-upload' -and 'upload_pdf' -in $tools -and 'list_pdf_folders' -in $tools
        Detail = "server=$serverName" })
    $folders = (Invoke-Mcp 'tools/call' @{ name = 'list_pdf_folders'; arguments = @{} } $key).Body.result.content[0].text | ConvertFrom-Json
    $results.Add([pscustomobject]@{ Check = 'MCP list_pdf_folders'; Expected = $Folder; Actual = $folders -join ','
        Passed = $Folder -in $folders; Detail = '' })
    $denied = (Invoke-Mcp 'tools/call' @{ name = 'upload_pdf'; arguments = @{ folder = 'neschvaleno'; filename = $filename; contentBase64 = $pdf } } $key).Body.result
    $results.Add([pscustomobject]@{ Check = 'MCP upload_pdf unapproved folder'; Expected = 'isError unknown_folder'
        Actual = "isError=$($denied.isError)"; Passed = $denied.isError -and $denied.content[0].text -like '*unknown_folder*'
        Detail = $denied.content[0].text })
}
finally {
    $env:PDF_UPLOAD_API_KEY = $previousKey
    $env:Logging__LogLevel__Default = $previousLogLevel
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id }
}

$results | Format-Table -AutoSize -Wrap | Out-String -Width 200 | Write-Host
if ($results.Count -ne 8 -or ($results | Where-Object { -not $_.Passed })) { throw 'Local PDF upload test failed' }
Write-Host 'Local PDF upload test passed.'
