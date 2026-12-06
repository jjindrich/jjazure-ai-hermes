param(
    [Parameter(Mandatory)][string]$Url,
    [string]$CredentialFile = (Join-Path (Split-Path $PSScriptRoot -Parent) 'config-secret\openwebui-admin.json'),
    [string]$Prompt = 'Naplánuj nám víkendový výlet z Prahy do Českého ráje na příští sobotu a neděli. Jedeme 2 dospělí a 1 dítě (8 let) autem, rozpočet celkem 6000 Kč, chceme skalní města, nenáročné procházky a jednu noc v penzionu.',
    [string]$OutFile = (Join-Path $PSScriptRoot 'artifacts\trip-result.md'),
    [int]$TimeoutMinutes = 25,
    # Sandbox running the stack; used to prove skill_view + delegate_task from the Hermes agent log
    # (the OpenAI-compatible API streams only the final text, not tool progress).
    [string]$SandboxId
)

$ErrorActionPreference = 'Stop'
$Url = $Url.TrimEnd('/')
function Assert($condition, [string]$message) {
    if (-not $condition) { throw "FAIL: $message" }
    Write-Output "OK: $message"
}
function Get-Status([scriptblock]$request) {
    try { & $request | Out-Null; 200 } catch { [int]$_.Exception.Response.StatusCode }
}

Assert ((Invoke-RestMethod "$Url/health" -TimeoutSec 30).status -eq $true) 'Open WebUI health'
Assert ((Get-Status { Invoke-RestMethod "$Url/api/models" -TimeoutSec 30 }) -eq 401) 'API without login is rejected (401)'
$probe = @{ name = 'probe'; email = "probe-$([guid]::NewGuid().ToString('N').Substring(0, 8))@example.com"; password = [guid]::NewGuid().ToString() } | ConvertTo-Json
Assert ((Get-Status { Invoke-RestMethod "$Url/api/v1/auths/signup" -Method Post -ContentType 'application/json' -Body $probe -TimeoutSec 30 }) -eq 403) 'Public sign-up is disabled (403)'

$admin = Get-Content -LiteralPath $CredentialFile -Raw | ConvertFrom-Json
$signin = Invoke-RestMethod "$Url/api/v1/auths/signin" -Method Post -ContentType 'application/json' `
    -Body (@{ email = $admin.email; password = $admin.password } | ConvertTo-Json) -TimeoutSec 30
$admin = $null
Assert ($signin.role -eq 'admin') 'Admin sign-in'
$headers = @{ Authorization = "Bearer $($signin.token)" }
$models = Invoke-RestMethod "$Url/api/models" -Headers $headers -TimeoutSec 60
Assert ($models.data.id -contains 'hermes-agent') 'Model hermes-agent is available through Open WebUI'

function Get-ToolCount([string]$tool) {
    $out = aca sandbox exec --id $SandboxId -c "grep -c 'tool $tool completed' /opt/data/logs/agent.log || true" 2>$null
    [int](($out | Where-Object { $_ -match '^\d+$' } | Select-Object -Last 1) ?? 0)
}
if ($SandboxId) {
    $skillBefore = Get-ToolCount 'skill_view'
    $delegateBefore = Get-ToolCount 'delegate_task'
}

# Real trip request through the Open WebUI API (same path as the chat UI), streamed.
$client = [Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromMinutes($TimeoutMinutes)
$client.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $signin.token)
$body = @{ model = 'hermes-agent'; stream = $true; messages = @(@{ role = 'user'; content = $Prompt }) } | ConvertTo-Json -Depth 5
$message = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, "$Url/api/chat/completions")
$message.Content = [Net.Http.StringContent]::new($body, [Text.Encoding]::UTF8, 'application/json')
$started = Get-Date
$response = $client.SendAsync($message, [Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
Assert $response.IsSuccessStatusCode "Chat request accepted (HTTP $([int]$response.StatusCode))"
$reader = [IO.StreamReader]::new($response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
$text = [Text.StringBuilder]::new()
$finish = $null
$lastReport = Get-Date
while ($null -ne ($line = $reader.ReadLine())) {
    if (-not $line.StartsWith('data:')) { continue }
    $data = $line.Substring(5).Trim()
    if ($data -eq '[DONE]') { break }
    try { $json = $data | ConvertFrom-Json } catch { continue }
    if ($json.error) { throw "FAIL: provider error: $($json.error | ConvertTo-Json -Compress)" }
    $choice = $json.choices | Select-Object -First 1
    if ($choice.delta.content) { [void]$text.Append($choice.delta.content) }
    if ($choice.finish_reason) { $finish = $choice.finish_reason }
    if (((Get-Date) - $lastReport).TotalSeconds -ge 30) {
        Write-Output ("  ... {0:n0} s, {1} znaků" -f ((Get-Date) - $started).TotalSeconds, $text.Length)
        $lastReport = Get-Date
    }
}
$client.Dispose()
$result = $text.ToString()
New-Item -ItemType Directory -Force -Path (Split-Path $OutFile -Parent) | Out-Null
Set-Content -LiteralPath $OutFile -Value $result -Encoding utf8
Write-Output ("Odpověď: {0} znaků za {1:n0} s, finish_reason={2}, uloženo do {3}" -f `
    $result.Length, ((Get-Date) - $started).TotalSeconds, $finish, $OutFile)

Assert ($finish -eq 'stop') 'Stream finished with stop'
if ($SandboxId) {
    Assert ((Get-ToolCount 'skill_view') -gt $skillBefore) 'Hermes loaded the trip-planner skill (skill_view in agent.log)'
    Assert ((Get-ToolCount 'delegate_task') -gt $delegateBefore) 'Hermes delegated to specialists (delegate_task in agent.log)'
} else {
    Write-Warning 'SandboxId not provided; skipping skill/delegation log check.'
}
foreach ($section in 'Shrnutí rozhodnutí', 'Předpověď počasí', 'Harmonogram', 'Rozpočet', 'Jak Hermes koordinoval agenty') {
    Assert ($result -match [regex]::Escape($section)) "Itinerary contains section '$section'"
}
Assert ($result -match '(?i)rezerv') 'Budget mentions the contingency reserve'
