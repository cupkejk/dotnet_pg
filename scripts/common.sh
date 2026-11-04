#!/usr/bin/env bash
# Shared settings for the cluster scripts. Source it, do not run it.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DATA="${PARKING_DATA:-$ROOT/data}"
CONFIG=Release
BIN_NODE="$ROOT/src/Ledger.Node/bin/$CONFIG/net10.0/Ledger.Node"
BIN_CLI="$ROOT/src/Ledger.Cli/bin/$CONFIG/net10.0/parking"
BIN_VERIFY="$ROOT/src/Ledger.Verifier/bin/$CONFIG/net10.0/Ledger.Verifier"
OPERATOR_KEY="$DATA/operator.pub"

NODES=(A B C)
declare -A PORTS=([A]=5001 [B]=5002 [C]=5003)

node_url() { echo "http://127.0.0.1:${PORTS[$1]}"; }

peers_of() {
    local self=$1 peers="" id
    for id in "${NODES[@]}"; do
        [[ $id == "$self" ]] && continue
        peers+="${peers:+,}$id=$(node_url "$id")"
    done
    echo "$peers"
}

check_node_id() {
    [[ -n ${PORTS[${1:-}]:-} ]] || { echo "unknown node '${1:-}', expected one of: ${NODES[*]}" >&2; exit 2; }
}

ensure_built() {
    if [[ ! -x $BIN_NODE || ! -x $BIN_CLI || ! -x $BIN_VERIFY ]]; then
        echo "building ($CONFIG)..." >&2
        dotnet build "$ROOT/ParkingLedger.slnx" -c "$CONFIG" -v quiet -nologo >&2
    fi
}

pid_file() { echo "$DATA/pids/$1.pid"; }

is_running() {
    local file
    file=$(pid_file "$1")
    [[ -f $file ]] && kill -0 "$(cat "$file")" 2>/dev/null
}

start_node() {
    local id=$1
    if is_running "$id"; then
        echo "node $id already running (pid $(cat "$(pid_file "$id")"))"
        return
    fi
    [[ -f $OPERATOR_KEY ]] || { echo "missing $OPERATOR_KEY, run scripts/setup-users.sh first" >&2; exit 1; }
    mkdir -p "$DATA/pids" "$DATA/logs"
    nohup "$BIN_NODE" --id "$id" --port "${PORTS[$id]}" --data "$DATA/$id" \
        --operator-key "@$OPERATOR_KEY" --peers "$(peers_of "$id")" \
        >> "$DATA/logs/$id.log" 2>&1 < /dev/null &
    local pid=$!
    echo "$pid" > "$(pid_file "$id")"
    for _ in $(seq 50); do
        if ! kill -0 "$pid" 2>/dev/null; then
            rm -f "$(pid_file "$id")"
            echo "node $id failed to start, last log lines:" >&2
            tail -n 5 "$DATA/logs/$id.log" >&2
            exit 1
        fi
        curl -sf "$(node_url "$id")/status" 2>/dev/null | grep -q "\"nodeId\": \"$id\"" && break
        sleep 0.1
    done
    echo "node $id started on $(node_url "$id") (pid $pid, log data/logs/$id.log)"
}

stop_node() {
    local id=$1 signal=${2:-TERM} pid
    if ! is_running "$id"; then
        echo "node $id is not running"
        rm -f "$(pid_file "$id")"
        return
    fi
    pid=$(cat "$(pid_file "$id")")
    kill "-$signal" "$pid"
    for _ in $(seq 50); do
        kill -0 "$pid" 2>/dev/null || break
        sleep 0.1
    done
    rm -f "$(pid_file "$id")"
    echo "node $id stopped ($signal)"
}

wait_for_leader() {
    local id
    for _ in $(seq 100); do
        for id in "${NODES[@]}"; do
            if curl -sf "$(node_url "$id")/status" 2>/dev/null | grep -q '"role": "LEADER"'; then
                echo "leader elected: $id"
                return 0
            fi
        done
        sleep 0.2
    done
    echo "no leader elected" >&2
    return 1
}

# Value of a top-level field in the indented JSON returned by /status.
status_field() {
    sed -n "s/^  \"$2\": \"\{0,1\}\([^\",]*\)\"\{0,1\},\{0,1\}$/\1/p" <<< "$1" | head -n 1
}

# Waits until every node is reachable, follows the same leader and has applied
# the same log (same index and head hash).
wait_for_sync() {
    local timeout=${1:-20} id status views
    for _ in $(seq $((timeout * 5))); do
        views=()
        for id in "${NODES[@]}"; do
            status=$(curl -sf "$(node_url "$id")/status" 2>/dev/null) || { views+=("down"); continue; }
            views+=("$(status_field "$status" leaderId)|$(status_field "$status" lastApplied)|$(status_field "$status" lastLogHash)")
        done
        if [[ ${views[0]} != down && ${views[0]} != \|* ]] \
            && [[ $(printf '%s\n' "${views[@]}" | sort -u | wc -l) -eq 1 ]]; then
            IFS='|' read -r leader applied hash <<< "${views[0]}"
            echo "all nodes in sync: leader $leader, applied $applied, head ${hash:0:12}"
            return 0
        fi
        sleep 0.2
    done
    echo "nodes did not converge within ${timeout}s: ${views[*]}" >&2
    return 1
}
