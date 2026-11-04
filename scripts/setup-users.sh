#!/usr/bin/env bash
# Creates key pairs for the operator and the test users (kept in the user's wallet,
# never in node data) and exports the operator public key for the nodes.
# Each private key is encrypted with a password typed by its user
# (or taken from PARKING_PASSWORD_<USER>).
source "$(dirname "$0")/common.sh"
ensure_built
mkdir -p "$DATA"
for user in operator alice bob charlie; do
    if "$BIN_CLI" pubkey "$user" > /dev/null 2>&1; then
        echo "wallet '$user' already exists"
    else
        "$BIN_CLI" keygen "$user"
    fi
done
"$BIN_CLI" pubkey operator > "$OPERATOR_KEY"
echo "operator public key written to $OPERATOR_KEY"
