#!/usr/bin/env bash
# Starts nodes A, B and C, each with its own SQLite database in data/<id>/.
source "$(dirname "$0")/common.sh"
ensure_built
for id in "${NODES[@]}"; do
    start_node "$id"
done
wait_for_leader
