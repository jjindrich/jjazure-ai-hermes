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
# The JJai workspace plugin ships in the image and is refreshed on every start.
install -d -o hermes -g hermes -m 700 "$data/workspace" "$data/plugins" "$data/plugins/jjai-workspace"
install -o hermes -g hermes -m 600 /opt/jjai/plugins/jjai-workspace/plugin.yaml \
    /opt/jjai/plugins/jjai-workspace/__init__.py "$data/plugins/jjai-workspace/"
rm -rf "$data/plugins/jjai-workspace/__pycache__"
# ACA writes the MCP connectors attached at creation into root's Copilot config. The egress proxy adds the
# group identity's token for their gateway URLs, so Hermes needs only the URLs. "adc" is the proxy itself.
s6-setuidgid hermes /opt/hermes/.venv/bin/python - "$data/config.yaml" \
    "$(cat /root/.copilot/mcp-config.json 2>/dev/null || echo '{}')" "$data/workspace" <<'PY'
import json, os, re, sys
from ruamel.yaml import YAML
path, platform, workspace = sys.argv[1], json.loads(sys.argv[2]).get('mcpServers') or {}, sys.argv[3]
managed = {
    re.sub(r'\W', '_', name): {'url': server['url'], 'timeout': 120, 'connect_timeout': 60,
                               'tools': {'resources': False, 'prompts': False}}
    for name, server in platform.items()
    if name != 'adc' and server.get('type') == 'http' and server.get('url')
}
yaml = YAML()
yaml.width = 4096
with open(path) as f:
    config = yaml.load(f) or {}
snapshot = lambda: json.dumps(config, sort_keys=True, default=str)
before = snapshot()

def as_list(value):
    # `hermes config set` may store a list as a "[a, b]" string.
    if isinstance(value, str):
        try:
            value = json.loads(value.replace("'", '"'))
        except ValueError:
            value = value.strip().strip('[]').split(',')
    return [str(item).strip() for item in (value or []) if str(item).strip()]

servers = config.get('mcp_servers') or {}
# Drop connectors this sandbox no longer has and the pre-connector direct backend entry.
for name in [name for name, server in servers.items() if name not in managed and (
        '/api/connectorGateways/' in str((server or {}).get('url', '')) or name == 'jjai_pdf')]:
    del servers[name]
servers.update(managed)
if servers or 'mcp_servers' in config:
    config['mcp_servers'] = servers
# stage2-hook seeds config.yaml only on first boot, so settings JJai depends on are enforced here.
def section(parent, key):
    if not isinstance(parent.get(key), dict):
        parent[key] = {}
    return parent[key]

agent = section(config, 'agent')
disabled = as_list(agent.get('disabled_toolsets'))
agent['disabled_toolsets'] = disabled + [n for n in ('terminal', 'file', 'connections') if n not in disabled]
section(config, 'terminal')['cwd'] = workspace
plugins = section(config, 'plugins')
enabled = as_list(plugins.get('enabled'))
plugins['enabled'] = enabled + [n for n in ('jjai-workspace',) if n not in enabled]
plugins['disabled'] = [n for n in as_list(plugins.get('disabled')) if n != 'jjai-workspace']
section(section(plugins, 'entries'), 'jjai-workspace')['mcp_allowlist'] = ['jjai_pdf']
if snapshot() != before:
    with open(path + '.tmp', 'w') as f:
        yaml.dump(config, f)
    os.replace(path + '.tmp', path)
print('MCP connectors:', ', '.join(sorted(managed)) or 'none')
PY
s6-setuidgid hermes /opt/hermes/.venv/bin/hermes config set webapp.public_url "$(cat /opt/jjai/public-url)"
exec s6-setuidgid hermes /opt/hermes/.venv/bin/hermes gateway run --no-supervise --external-supervisor
