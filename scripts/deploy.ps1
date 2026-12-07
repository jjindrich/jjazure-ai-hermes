#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Subscription = '80214fc0-7aff-43b6-bbff-cf81a36cbb10',
    [string]$ResourceGroup = 'rg-jjsandbox',
    [string]$Deployment = 'jjaihermes',
    [string]$AllowedUser = 'jjadmin@jjazdev.org',
    [string]$RestoreArchive,
    # Update this existing sandbox in place (keeps its UUID, URL and data) instead of creating one.
    [guid]$SandboxId
)
$ErrorActionPreference = 'Stop'
if ($SandboxId -and $RestoreArchive) { throw 'RestoreArchive applies only to a new sandbox.' }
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
$context = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "jjai-build-$([guid]::NewGuid())")
$inputs = 'Dockerfile', 'config.yaml', 'SOUL.md', 'SKILL.md', 'start.sh'
$hermes = Join-Path $PSScriptRoot '..' 'hermes'
try {
    # Do not let the remote build client upload the checkout, backups or ignored files.
    foreach ($file in $inputs) { Copy-Item -LiteralPath (Join-Path $hermes $file) -Destination $context }
    if ($SandboxId) {
        # Labels, image and environment of an existing sandbox are immutable; only egress and files change.
        $sandbox = aca sandbox get --group $group --id $SandboxId -o json | ConvertFrom-Json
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
        $port[0].url -ne "https://$id--9120.$env:ACA_REGION.adcproxy.io") { throw 'Unexpected sandbox, image or HTTPS port.' }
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
            $header.Count -ne 1 -or $header.name -ne 'Authorization' -or $header.operation -ne 'Set' -or
            $secret.secretId -cne $ref.secretId -or $secret.secretKey -cne $ref.secretKey -or $secret.format -cne $ref.format) {
            throw "Egress rule $($expected.name) differs from Bicep; gateway remains stopped."
        }
    }
    if ($sandbox.state -eq 'Stopped') { aca sandbox resume --group $group --id $id | Out-Null }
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
        foreach ($file in $inputs[1..4]) { aca sandbox fs cp --group $group (Join-Path $context.FullName $file) "${id}:/tmp/jjai-update-$file" }
        $vars = ($spec.environment.GetEnumerator() | ForEach-Object { "$($_.Key)='$($_.Value)'" }) -join ' '
        # Same layout as the image. Older sandboxes carry legacy secrets in their environment; drop them for the gateway.
        $update = @"
set -eu
cd /tmp
sed 's/\r`$//' jjai-update-start.sh > /opt/jjai/start.sh && chmod 755 /opt/jjai/start.sh
install -m 644 jjai-update-config.yaml /opt/hermes/cli-config.yaml.example
install -m 644 jjai-update-SOUL.md /opt/hermes/docker/SOUL.md
install -D -m 644 jjai-update-SKILL.md /opt/hermes/skills/travel/trip-planner/SKILL.md
install -o hermes -g hermes -m 600 jjai-update-SOUL.md /opt/data/SOUL.md
rm -rf jjai-update-* /opt/jjai/config.yaml /opt/jjai/SOUL.md /opt/jjai/skills /opt/data/.jjai-volume-ready /opt/data/.jjai-configured
pkill -TERM -f '[g]ateway run --no-supervise' || true
for i in `$(seq 30); do pgrep -f '[g]ateway run --no-supervise' >/dev/null || break; sleep 1; done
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
} finally {
    foreach ($file in $inputs) {
        $path = Join-Path $context.FullName $file
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    [IO.Directory]::Delete($context.FullName)
    Remove-Item -LiteralPath $tmp
}
