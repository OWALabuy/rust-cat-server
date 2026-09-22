#!/usr/bin/env bash
set -euo pipefail

server_root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cd "$server_root"

if [[ ! -x ./RustDedicated ]]; then
    printf 'RustDedicated is missing. Update the server first.\n' >&2
    exit 1
fi

if [[ -f ./carbon/tools/environment.sh ]]; then
    # Carbon's Linux loader environment.
    source ./carbon/tools/environment.sh
fi

mkdir -p logs

exec ./RustDedicated \
    -batchmode \
    -nographics \
    -insecure \
    -logfile logs/local-server.log \
    +server.ip 127.0.0.1 \
    +server.port 28015 \
    +server.queryport 28016 \
    +server.identity localdev \
    +server.hostname "Local Carbon Plugin Lab" \
    +server.level "Procedural Map" \
    +server.seed 424242 \
    +server.worldsize 3000 \
    +server.maxplayers 2 \
    +server.saveinterval 600 \
    +server.encryption 0 \
    +app.port 1-
