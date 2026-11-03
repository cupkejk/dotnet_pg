#!/usr/bin/env bash
# usage: partition.sh <node>...  - cuts the given nodes off from the remaining ones.
# Example: partition.sh A   gives the split  A | B,C
source "$(dirname "$0")/common.sh"
[[ $# -gt 0 ]] || { echo "usage: $0 <node>..." >&2; exit 2; }

declare -A left=()
for id in "$@"; do
    check_node_id "$id"
    left[$id]=1
done
right=()
for id in "${NODES[@]}"; do
    [[ -z ${left[$id]:-} ]] && right+=("$id")
done

json_list() { local IFS=,; printf '["%s"]' "$(sed 's/,/","/g' <<< "$*")"; }

for id in "${NODES[@]}"; do
    if [[ -n ${left[$id]:-} ]]; then blocked=$(json_list "${right[@]}"); else blocked=$(json_list "${!left[@]}"); fi
    curl -sf -X POST "$(node_url "$id")/admin/partition" -d "{\"block\":$blocked}" > /dev/null \
        && echo "node $id blocks $blocked" \
        || echo "node $id unreachable"
done
echo "partition: $* | ${right[*]}"
