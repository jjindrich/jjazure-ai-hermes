#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Subscription = '80214fc0-7aff-43b6-bbff-cf81a36cbb10',
    [string]$ResourceGroup = 'rg-jjsandbox',
    [string]$Deployment = 'jjaihermes',
    [string]$AllowedUser = 'jjadmin@jjazdev.org',
    [string]$RestoreArchive,
    # Update this existing sandbox in place (keeps its UUID, URL and data) instead of creating one.
    [guid]$SandboxId,
    # Create a new sandbox and move JJai's data from this one into it. The old sandbox is not deleted.
    [guid]$MigrateFrom
)
$ErrorActionPreference = 'Stop'
if ($SandboxId -and ($RestoreArchive -or $MigrateFrom)) { throw 'RestoreArchive and MigrateFrom apply only to a new sandbox.' }
if ($RestoreArchive -and $MigrateFrom) { throw 'Use either RestoreArchive or MigrateFrom.' }
$PSNativeCommandUseErrorActionPreference = $true
# Only operations outside ARM: image build, regional sandbox apply, Entra callback.
$outputs = az deployment group show --subscription $Subscription -g $ResourceGroup -n $Deployment --query properties.outputs -o json | ConvertFrom-Json -AsHashtable
$group = $outputs.sandboxGroup.value
$env:ACA_SUBSCRIPTION = $Subscription
$env:ACA_RESOURCE_GROUP = $ResourceGroup
$env:ACA_REGION = $outputs.region.value
$spec = $outputs.sandbox.value
if (-not $group -or $spec.labels.name -ne 'jjaihermes') { throw 'Expected a JJai Bicep deployment.' }
$selector = "name=$($spec.labels.name)"
if (-not $SandboxId) {
    $found = aca sandbox list --group $group -l $selector -o json | ConvertFrom-Json
    if ($found) { throw "Sandbox with $selector already exists: $($found.id -join ', '). Use -SandboxId to update it." }
}
if ($RestoreArchive) { $RestoreArchive = (Get-Item -LiteralPath $RestoreArchive -ErrorAction Stop).FullName }

foreach ($rule in $spec.egressPolicy.rules) {
    $ref = $rule.action.headers[0].valueRef.secretRef
    aca sandboxgroup secret show --group $group --name $ref.secretId --key $ref.secretKey | Out-Null
}
# A sandbox can use only MCP connectors attached to its group, and opts in to them only at creation.
$connections = @($spec.gatewayConnections | ForEach-Object resourceId)
function Get-ConnectorSet($Sandbox) { (@($Sandbox.gatewayConnections | ForEach-Object resourceId) | Sort-Object) -join ' ' }
$attached = @(aca sandboxgroup connector list --group $group -o json | ConvertFrom-Json)
foreach ($connection in $connections) {
    if (-not ($attached | Where-Object resourceId -eq $connection)) {
        # Also grants the group's system identity an access policy on the connector's connection.
        aca sandboxgroup connector add --group $group --connection-id $connection --authorization system | Out-Null
    }
}
$client = $spec.environment.HERMES_DASHBOARD_OIDC_CLIENT_ID
$app = az ad app show --id $client --query '{id:id,audience:signInAudience}' -o json | ConvertFrom-Json
$sp = az ad sp show --id $client --query '{id:id,required:appRoleAssignmentRequired}' -o json | ConvertFrom-Json
$graph = 'https://graph.microsoft.com/v1.0'
$user = az rest -u "$graph/users/$([uri]::EscapeDataString($AllowedUser))?`$select=id,accountEnabled" | ConvertFrom-Json
$assignments = az rest -u "$graph/servicePrincipals/$($sp.id)/appRoleAssignedTo" | ConvertFrom-Json
if ($app.audience -ne 'AzureADMyOrg' -or !$user.accountEnabled -or !$sp.required -or $assignments.'@odata.nextLink' -or
    $assignments.value.Count -ne 1 -or $assignments.value[0].principalId -ne $user.id) {
    throw 'Expected a single-tenant app assigned only to the enabled allowed user.'
}

$tmp = New-TemporaryFile
$archive = $null
$context = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "jjai-build-$([guid]::NewGuid())")
$publishDir = $null
$inputs = 'Dockerfile', 'config.yaml', 'SOUL.md', 'SKILL.md', 'start.sh',
    'skills/electricity-billing/SKILL.md',
    'plugins/jjai-workspace/plugin.yaml', 'plugins/jjai-workspace/__init__.py'
$repoRoot = Join-Path $PSScriptRoot '..'
$hermes = Join-Path $repoRoot 'hermes'
$triggerSrc = Join-Path $repoRoot 'trigger'
try {
    # Do not let the remote build client upload the checkout, backups or ignored files.
    foreach ($file in $inputs) {
        $target = Join-Path $context.FullName $file
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Copy-Item -LiteralPath (Join-Path $hermes $file) -Destination $target
    }
    $triggerContext = New-Item -ItemType Directory -Force -Path (Join-Path $context.FullName 'trigger')
    Copy-Item -LiteralPath (Join-Path $triggerSrc 'JJai.EmailTrigger.csproj') -Destination $triggerContext.FullName
    Get-ChildItem -LiteralPath $triggerSrc -Filter '*.cs' -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $triggerContext.FullName
    }
    if ($SandboxId) {
        $publishDir = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "jjai-trigger-pub-$([guid]::NewGuid())")
        dotnet publish (Join-Path $triggerSrc 'JJai.EmailTrigger.csproj') -c Release -r linux-x64 `
            --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -o $publishDir.FullName --nologo | Out-Host
        if (-not (Test-Path -LiteralPath (Join-Path $publishDir.FullName 'jjai-email-trigger'))) {
            throw 'Failed to publish jjai-email-trigger linux-x64 binary.'
        }
    }
    if ($MigrateFrom) {
        # Consistent SQLite copies plus user data; no .env, auth caches, locks, sessions or old configuration.
        $export = @'
set -eu
rm -f /tmp/jjai-state.tgz
/command/s6-setuidgid hermes /opt/hermes/.venv/bin/python - <<'PY'
import hashlib, os, sqlite3, tarfile, tempfile
from contextlib import closing
src = '/opt/data'
keep = lambda m: None if m.name.endswith('.lock') or not (m.isdir() or m.isfile()) else m
with tempfile.TemporaryDirectory() as tmp, tarfile.open('/tmp/jjai-state.tgz', 'w:gz') as archive:
    for name in ['state.db', 'kanban.db', 'projects.db', 'response_store.db', 'runs_idempotency.db', 'cron/executions.db']:
        if os.path.isfile(os.path.join(src, name)):
            copy = os.path.join(tmp, name.replace('/', '_'))
            with closing(sqlite3.connect(os.path.join(src, name))) as live, closing(sqlite3.connect(copy)) as backup:
                live.backup(backup)
            archive.add(copy, name)
    for name in ['ui-preferences.json', 'channel_directory.json', 'memories', 'skills', 'assets']:
        if os.path.exists(os.path.join(src, name)):
            archive.add(os.path.join(src, name), name, filter=keep)
with open('/tmp/jjai-state.tgz', 'rb') as f:
    print(hashlib.sha256(f.read()).hexdigest())
PY
'@
        $digest = aca sandbox exec --group $group --id $MigrateFrom -c ($export -replace "`r", '') |
            Where-Object { $_ -match '^[0-9a-f]{64}$' } | Select-Object -Last 1
        if (-not $digest) { throw "Could not export JJai data from $MigrateFrom." }
        $archive = Join-Path ([IO.Path]::GetTempPath()) "jjai-state-$([guid]::NewGuid()).tgz"
        aca sandbox fs cp --group $group "${MigrateFrom}:/tmp/jjai-state.tgz" $archive
        aca sandbox exec --group $group --id $MigrateFrom -c 'rm -f /tmp/jjai-state.tgz' | Out-Null
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $digest) { throw 'State archive was corrupted in transfer.' }
        $RestoreArchive = $archive
        Write-Host "Exported JJai data from $MigrateFrom."
    }
    if ($SandboxId) {
        # Labels, image, environment and MCP connectors of an existing sandbox are immutable; only egress and files change.
        $sandbox = aca sandbox get --group $group --id $SandboxId -o json | ConvertFrom-Json
        if ((Get-ConnectorSet $sandbox) -ne (($connections | Sort-Object) -join ' ')) {
            throw "Sandbox $SandboxId has other MCP connectors than Bicep; they are fixed at creation. Use -MigrateFrom $SandboxId."
        }
        $spec.egressPolicy | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $tmp -Encoding utf8NoBOM
        aca sandbox egress apply --group $group --id $SandboxId --file $tmp | Out-Null
    } else {
        $build = aca sandboxgroup disk create --group $group --name jjaihermes --source $context.FullName -o json | ConvertFrom-Json
        if ($build.state -ne 'Ready' -or !$build.diskImage.id) { throw 'Image is not ready. Inspect the build before retrying.' }
        $spec.diskId = $build.diskImage.id
        $spec | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $tmp -Encoding utf8NoBOM
        aca sandbox validate --file $tmp
        aca sandbox apply --group $group --file $tmp | Out-Null
        $sandbox = aca sandbox get --group $group -l $selector -o json | ConvertFrom-Json
    }
    $id = [guid]$sandbox.id
    $port = @($sandbox.ports | Where-Object port -eq 9120)
    if ($id -eq [guid]::Empty -or $port.Count -ne 1 -or (!$SandboxId -and $sandbox.sourcesRef.diskImage.id -ne $spec.diskId) -or
        (Get-ConnectorSet $sandbox) -ne (($connections | Sort-Object) -join ' ') -or
        $port[0].url -ne "https://$id--9120.$env:ACA_REGION.adcproxy.io") { throw 'Unexpected sandbox, image, MCP connectors or HTTPS port.' }
    $url = $port[0].url
    Write-Host "Sandbox: $id ($url)"
    $effective = aca sandbox egress show --group $group --id $id -o json | ConvertFrom-Json
    if ($effective.defaultAction -ne $spec.egressPolicy.defaultAction -or $effective.trafficInspection -ne 'Full' -or
        $effective.rules.Count -ne $spec.egressPolicy.rules.Count) {
        throw 'Egress policy was not installed as requested; gateway remains stopped.'
    }
    foreach ($expected in $spec.egressPolicy.rules) {
        $actual = @($effective.rules | Where-Object name -eq $expected.name)
        $header = $actual.action.headers
        $secret = $header.valueRef.secretRef
        $ref = $expected.action.headers[0].valueRef.secretRef
        if ($actual.Count -ne 1 -or $actual.match.host -ne $expected.match.host -or $actual.match.path -cne $expected.match.path -or
            ($actual.match.methods -join ',') -ne ($expected.match.methods -join ',') -or
            ($actual.match.scheme -and $actual.match.scheme -ne 'https') -or $actual.action.type -ne 'Transform' -or
            $header.Count -ne 1 -or $header.name -ne $expected.action.headers[0].name -or $header.operation -ne 'Set' -or
            $secret.secretId -cne $ref.secretId -or $secret.secretKey -cne $ref.secretKey -or $secret.format -cne $ref.format) {
            throw "Egress rule $($expected.name) differs from Bicep; gateway remains stopped."
        }
    }
    if ($sandbox.state -eq 'Stopped') { aca sandbox resume --group $group --id $id | Out-Null }
    if ($SandboxId) {
        aca sandbox fs cp --group $group (Join-Path $publishDir.FullName 'jjai-email-trigger') "${id}:/tmp/jjai-update-email-trigger"
    }
    if ($connections) {
        # Every connector must answer through the egress proxy, which adds the group identity's token.
        $probeBin = if ($SandboxId) { '/tmp/jjai-update-email-trigger' } else { '/opt/jjai/jjai-email-trigger' }
        $names = $connections | ForEach-Object { ($_ -split '/')[-1] }
        $probe = "set -eu; chmod 755 $probeBin; DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/jjai-dotnet-probe $probeBin probe-mcp /root/.copilot/mcp-config.json $($names -join ' '); rm -rf /tmp/jjai-dotnet-probe"
        $answers = aca sandbox exec --group $group --id $id -c $probe
        foreach ($name in $names) {
            if (-not ($answers -match "^MCP connector $([regex]::Escape($name)): ")) { throw "MCP connector $name does not answer; gateway remains stopped." }
        }
        $answers | Where-Object { $_ -like 'MCP connector *' } | ForEach-Object { Write-Host $_ }
    }
    if ($RestoreArchive) {
        aca sandbox fs cp --group $group $RestoreArchive "${id}:/tmp/jjai-state.tgz"
        $restore = @'
set -eu
install -d -o hermes -g hermes -m 700 /opt/data
chown hermes:hermes /tmp/jjai-state.tgz
/command/s6-setuidgid hermes /opt/hermes/.venv/bin/python - <<'PY'
import tarfile
from pathlib import PurePosixPath
files = {'state.db', 'kanban.db', 'projects.db', 'response_store.db', 'runs_idempotency.db',
         'cron/executions.db', 'ui-preferences.json', 'channel_directory.json'}
with tarfile.open('/tmp/jjai-state.tgz', 'r:gz') as archive:
    for member in archive:
        path = PurePosixPath(member.name)
        if path.is_absolute() or '..' in path.parts or not (member.isdir() or member.isfile()):
            raise ValueError(f'Unsafe archive entry: {path}')
        if not (str(path) in files or (member.isdir() and str(path) in {'.', 'cron'})
                or path.parts[:1] in [('skills',), ('memories',), ('assets',)]):
            raise ValueError(f'Unexpected archive entry: {path}')
    archive.extractall('/opt/data', filter='data')
PY
rm /tmp/jjai-state.tgz
'@
        aca sandbox exec --group $group --id $id -c ($restore -replace "`r", '')
    }
    $appUri = "$graph/applications/$($app.id)"
    $callback = "$url/auth/callback"
    $redirects = @(az rest -u $appUri --query web.redirectUris -o json | ConvertFrom-Json | Where-Object { $_ })
    if ($callback -cnotin $redirects) {
        @{web = @{redirectUris = @($redirects + $callback)}} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $tmp -Encoding utf8NoBOM
        az rest -m PATCH -u $appUri --headers Content-Type=application/json --body "@$($tmp.FullName)" -o none
    }
    $confirmed = az rest -u $appUri --query web.redirectUris -o json | ConvertFrom-Json
    if ($callback -cnotin $confirmed) { throw 'Entra callback was not saved; gateway remains stopped.' }
    if ($SandboxId) {
        foreach ($file in $inputs | Select-Object -Skip 1) {
            $flat = $file -replace '[/\\]', '__'
            aca sandbox fs cp --group $group (Join-Path $context.FullName $file) "${id}:/tmp/jjai-update-$flat"
        }
        $vars = ($spec.environment.GetEnumerator() | ForEach-Object { "$($_.Key)='$($_.Value)'" }) -join ' '
        # Same layout as the image. Older sandboxes carry legacy secrets in their environment; drop them for the gateway.
        $update = @"
set -eu
cd /tmp
sed 's/\r`$//' jjai-update-start.sh > /opt/jjai/start.sh && chmod 755 /opt/jjai/start.sh
install -m 755 jjai-update-email-trigger /opt/jjai/jjai-email-trigger
rm -f /opt/jjai/email_trigger.py
install -m 644 jjai-update-config.yaml /opt/hermes/cli-config.yaml.example
install -m 644 jjai-update-SOUL.md /opt/hermes/docker/SOUL.md
install -D -m 644 jjai-update-SKILL.md /opt/hermes/skills/travel/trip-planner/SKILL.md
install -d -m 755 /opt/jjai/skills/electricity-billing /opt/hermes/skills/productivity/electricity-billing
sed 's/\r`$//' jjai-update-skills__electricity-billing__SKILL.md > /opt/jjai/skills/electricity-billing/SKILL.md
install -m 644 /opt/jjai/skills/electricity-billing/SKILL.md /opt/hermes/skills/productivity/electricity-billing/SKILL.md
install -o hermes -g hermes -m 600 jjai-update-SOUL.md /opt/data/SOUL.md
install -d -m 755 /opt/jjai/plugins/jjai-workspace
for f in plugin.yaml __init__.py; do sed 's/\r`$//' jjai-update-plugins__jjai-workspace__`$f > /opt/jjai/plugins/jjai-workspace/`$f; done
chmod 644 /opt/jjai/plugins/jjai-workspace/*
rm -rf jjai-update-* /opt/jjai/config.yaml /opt/jjai/SOUL.md /opt/data/.jjai-volume-ready /opt/data/.jjai-configured
pkill -TERM -f '[u]vicorn.*email_trigger:app' || true
pkill -TERM -f '[j]jai-email-trigger serve' || true
pkill -TERM -f '[g]ateway run --no-supervise' || true
for i in `$(seq 30); do pgrep -f '[g]ateway run --no-supervise' >/dev/null || break; sleep 1; done
pkill -KILL -f '[u]vicorn.*email_trigger:app' || true
pkill -KILL -f '[j]jai-email-trigger serve' || true
pkill -KILL -f '[g]ateway run --no-supervise' || true
printf '%s' '$url' > /opt/jjai/public-url
env -u HERMES_DASHBOARD_OIDC_CLIENT_SECRET -u TRIP_COPILOT_TOKEN PATH="/command:`$PATH" $vars \
  setsid /opt/jjai/start.sh </dev/null >/opt/data/logs/jjai-start.log 2>&1 &
"@
        aca sandbox exec --group $group --id $id -c ($update -replace "`r", '')
    } else {
        aca sandbox exec --group $group --id $id -c "printf '%s' '$url' > /opt/jjai/public-url.tmp && mv /opt/jjai/public-url.tmp /opt/jjai/public-url"
    }
    Write-Output $url
    if ($MigrateFrom) { Write-Host "Old sandbox $MigrateFrom was kept. Delete it and its callback only after checking the new UI and data." }
} finally {
    # The context holds only the copied inputs; the remote build does not write into it.
    if (Test-Path -LiteralPath $context.FullName) { Remove-Item -LiteralPath $context.FullName -Recurse -Force }
    if ($publishDir -and (Test-Path -LiteralPath $publishDir.FullName)) { Remove-Item -LiteralPath $publishDir.FullName -Recurse -Force }
    Remove-Item -LiteralPath $tmp
    # The exported archive holds personal conversations and memory.
    if ($archive -and (Test-Path -LiteralPath $archive)) { Remove-Item -LiteralPath $archive }
}
