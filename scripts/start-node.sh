#!/usr/bin/env bash
# usage: start-node.sh <A|B|C>  - (re)starts a single node; it catches up automatically.
source "$(dirname "$0")/common.sh"
check_node_id "${1:-}"
ensure_built
start_node "$1"
