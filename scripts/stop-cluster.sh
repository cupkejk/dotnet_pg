#!/usr/bin/env bash
source "$(dirname "$0")/common.sh"
for id in "${NODES[@]}"; do
    stop_node "$id"
done
