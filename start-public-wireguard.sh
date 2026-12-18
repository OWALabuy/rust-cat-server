#!/usr/bin/env bash
set -euo pipefail

server_root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cd "$server_root"

if [[ ! -x ./RustDedicated ]]; then
    printf 'RustDedicated is missing.\n' >&2
    exit 1
fi

if [[ ! -f ./public.env ]]; then
    printf 'Missing %s/public.env\n' "$server_root" >&2
    exit 1
fi

set -a
source ./public.env
set +a

if [[ -f ./carbon/tools/environment.sh ]]; then
    source ./carbon/tools/environment.sh
fi

mkdir -p logs server/public/cfg

exec ./RustDedicated \
    -batchmode \
    -nographics \
    -logfile logs/public-server.log \
    +server.ip 10.77.0.2 \
    +server.port 28015 \
    +server.queryport 28016 \
    +server.identity public \
    +server.level "Procedural Map" \
    +server.seed 2095638600 \
    +server.worldsize 4250 \
    +server.autouploadmap false \
    +rcon.ip 10.78.0.2 \
    +rcon.port 28017 \
    +rcon.password "$RCON_PASSWORD" \
    +rcon.web 1
