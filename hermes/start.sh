#!/bin/sh
set -eu
umask 077
: "${HERMES_DASHBOARD_OIDC_ISSUER:?}" "${HERMES_DASHBOARD_OIDC_CLIENT_ID:?}"
# ACA assigns the public URL after creation. Provisioning publishes it atomically.
until [ -s /opt/jjai/public-url ]; do sleep 2; done
/opt/hermes/docker/stage2-hook.sh
s6-setuidgid hermes /opt/hermes/.venv/bin/hermes config set webapp.public_url "$(cat /opt/jjai/public-url)"
exec s6-setuidgid hermes /opt/hermes/.venv/bin/hermes gateway run --no-supervise --external-supervisor
