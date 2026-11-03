#!/usr/bin/env bash
# usage: stop-node.sh <A|B|C> [--kill]  - stops a node (--kill simulates a crash with SIGKILL).
source "$(dirname "$0")/common.sh"
check_node_id "${1:-}"
signal=TERM
[[ ${2:-} == --kill ]] && signal=KILL
stop_node "$1" "$signal"
