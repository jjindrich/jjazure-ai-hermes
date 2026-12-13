#!/bin/sh
set -eu
umask 077
: "${HERMES_DASHBOARD_OIDC_ISSUER:?}" "${HERMES_DASHBOARD_OIDC_CLIENT_ID:?}"
# ACA assigns the public URL after creation. Provisioning publishes it atomically.
until [ -s /opt/jjai/public-url ]; do sleep 2; done
/opt/hermes/docker/stage2-hook.sh
data="${HERMES_HOME:-/opt/data}"
# Hermes runs as hermes; with root's HOME its tools resolved the default working directory to /root.
export HOME="$data"
export DOTNET_BUNDLE_EXTRACT_BASE_DIR="$data/.dotnet-extract"
# Prepare workspace, logs, and electricity-billing skill; remove legacy jjai-workspace plugin if present.
install -d -o hermes -g hermes -m 700 "$data/workspace" "$data/workspace/inbox" "$data/logs" \
    "$data/.dotnet-extract" "$data/skills/productivity/electricity-billing"
rm -rf "$data/plugins/jjai-workspace"
if [ -f /opt/jjai/skills/electricity-billing/SKILL.md ]; then
    install -o hermes -g hermes -m 600 /opt/jjai/skills/electricity-billing/SKILL.md \
        "$data/skills/productivity/electricity-billing/SKILL.md"
fi
if [ -x /opt/jjai/jjai-email-trigger ]; then
    printf '#!/bin/sh\nexport DOTNET_BUNDLE_EXTRACT_BASE_DIR="${HERMES_HOME:-/opt/data}/.dotnet-extract"\nexec /opt/jjai/jjai-email-trigger onedrive "$@"\n' > /usr/local/bin/jjai-onedrive
    chmod 755 /usr/local/bin/jjai-onedrive
fi
# ACA writes the MCP connectors attached at creation into root's Copilot config. The egress proxy adds the
# group identity's token for their gateway URLs, so Hermes needs only the URLs. "adc" is the proxy itself.
if [ -x /opt/jjai/jjai-email-trigger ]; then
    (cat /root/.copilot/mcp-config.json 2>/dev/null || echo '{}') | \
        s6-setuidgid hermes /opt/jjai/jjai-email-trigger sync-config \
        "$data/config.yaml" - "$data/workspace"
fi
s6-setuidgid hermes /opt/hermes/.venv/bin/hermes config set webapp.public_url "$(cat /opt/jjai/public-url)"
if [ -x /opt/jjai/jjai-email-trigger ]; then
    pkill -TERM -f '[u]vicorn.*email_trigger:app' || true
    pkill -TERM -f '[j]jai-email-trigger serve' || true
    s6-setuidgid hermes /opt/jjai/jjai-email-trigger serve >>"$data/logs/email-trigger-http.log" 2>&1 &
fi
exec s6-setuidgid hermes /opt/hermes/.venv/bin/hermes gateway run --no-supervise --external-supervisor
