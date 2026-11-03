#!/usr/bin/env bash
# Restores communication between all nodes.
source "$(dirname "$0")/common.sh"
for id in "${NODES[@]}"; do
    curl -sf -X DELETE "$(node_url "$id")/admin/partition" > /dev/null \
        && echo "node $id: partition removed" \
        || echo "node $id unreachable"
done
