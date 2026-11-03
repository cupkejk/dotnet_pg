#!/usr/bin/env bash
# Stops the cluster and deletes all node state, so a test run starts clean.
# Wallets (private keys) stay in the user's wallet; pass --wallets to delete them too.
source "$(dirname "$0")/common.sh"
for id in "${NODES[@]}"; do
    stop_node "$id" > /dev/null
done
for id in "${NODES[@]}"; do
    rm -rf "${DATA:?}/$id"
done
rm -rf "$DATA/logs" "$DATA/pids"

wallet="${PARKING_WALLET:-$HOME/.parking-wallet}"
rm -f "$wallet/labels.json"
if [[ ${1:-} == --wallets ]]; then
    rm -f "$wallet"/*.key.json "$OPERATOR_KEY"
    echo "wallets removed from $wallet"
fi
echo "node state removed"
