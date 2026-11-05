#!/usr/bin/env bash
# Runs the whole acceptance scenario T1-T14 against a fresh 3-node cluster.
# usage: scripts/demo.sh [--step]     --step waits for Enter before every test
source "$(dirname "$0")/common.sh"
ensure_built

STEP=0
[[ ${1:-} == --step ]] && STEP=1
WALLET="${PARKING_WALLET:-$HOME/.parking-wallet}"
OPS="$DATA/ops"
URL_A=$(node_url A)
URL_B=$(node_url B)
URL_C=$(node_url C)

# Each user normally types their own password; for an unattended run the demo
# uses these unless PARKING_PASSWORD_<USER> is already set.
for user in OPERATOR ALICE BOB CHARLIE; do
    var="PARKING_PASSWORD_$user"
    [[ -n ${!var:-} ]] || export "$var=${user,,}-demo-pass"
done

header() {
    echo
    echo "=================================================================="
    echo " $1"
    echo "=================================================================="
    if ((STEP)); then read -rp "[Enter] " _; fi
}

note() { echo; echo "# $*"; }

# Prints the command and runs it; REJECTED/FAILED results do not stop the demo.
run() {
    echo
    echo "\$ parking $*"
    "$BIN_CLI" "$@" || true
}

"$ROOT/scripts/reset.sh"
"$ROOT/scripts/setup-users.sh"
"$ROOT/scripts/start-cluster.sh"
mkdir -p "$OPS"
sleep 1

header "T1  Utworzenie aktywa: A1 -> Alice"
run issue --to alice --spot P-17 --date 2026-11-05 --label A1
run show A1

header "T2  Odczyt wlasciciela A1"
run owner A1

header "T3  Transfer A1: Alice -> Bob"
run transfer A1 --as alice --to bob
run show A1

header "T4  Charlie probuje przejac A1"
run transfer A1 --as charlie --to charlie
run show A1

header "T5  Bob wykorzystuje A1 (REDEEM)"
run redeem A1 --as bob
run show A1

header "T6  Ponowny REDEEM i transfer A1"
run redeem A1 --as bob
run show A1
run transfer A1 --as bob --to charlie
run show A1

header "T7  Autoryzacja kryptograficzna (A2)"
run issue --to alice --spot P-21 --date 2026-11-06 --label A2
note "klucz prywatny Alice (tylko po stronie uzytkownika, zaszyfrowany jej haslem): $WALLET/alice.key.json"
cat "$WALLET/alice.key.json"
echo
note "wezly znaja tylko klucze publiczne; podpis sprawdza src/Ledger.Core/State/LedgerState.cs (Validate)"
note "1) transfer A2 -> Bob bez podpisu"
run transfer A2 --from alice --to bob --unsigned
run show A2
note "2) transfer A2 -> Bob podpisany kluczem Charliego"
run transfer A2 --from alice --as charlie --to bob
run show A2
note "3) Alice podpisuje transfer swoim kluczem; operacja zapisana do pliku na potrzeby T8"
run sign transfer A2 --as alice --to bob --out "$OPS/t7-transfer.json"
run submit "$OPS/t7-transfer.json"
run show A2

header "T8  Ponowne wyslanie tej samej podpisanej operacji"
run submit "$OPS/t7-transfer.json"
run show A2

header "T9  Historia A3: ISSUE, TRANSFER, TRANSFER, REDEEM"
run issue --to alice --spot P-05 --date 2026-11-07 --label A3
run transfer A3 --as alice --to bob
run transfer A3 --as bob --to charlie
run redeem A3 --as charlie
run history A3

header "T10 Niezalezna weryfikacja A3 (bez API wezlow)"
note "frontend (./parking) nie jest uzywany; weryfikator czyta podpisany log z plikow baz wszystkich wezlow,"
note "sprawdza lancuch hashy i kazdy podpis, sam odtwarza stan i porownuje zrodla miedzy soba"
echo "\$ ./verify --db data/A/ledger.db,data/B/ledger.db,data/C/ledger.db --asset A3 --save data/ops/t10-log.json"
"$BIN_VERIFY" --operator-key "@$OPERATOR_KEY" --db "$DATA/A/ledger.db,$DATA/B/ledger.db,$DATA/C/ledger.db" \
    --asset A3 --save "$OPS/t10-log.json" || true
note "kontrola: zmiana jednego wpisu w zapisanym logu (REDEEM -> TRANSFER) jest wykrywana"
sed 's/\\"REDEEM\\"/\\"TRANSFER\\"/' "$OPS/t10-log.json" > "$OPS/t10-tampered.json"
echo "\$ ./verify --file data/ops/t10-tampered.json --asset A3"
"$BIN_VERIFY" --operator-key "@$OPERATOR_KEY" --file "$OPS/t10-tampered.json" --asset A3 | grep -E "source|hash chain" || true

header "T11 Replikacja: A4 -> Alice, transfer Alice -> Bob przez wezel A"
run issue --to alice --spot P-09 --date 2026-11-08 --label A4 --node "$URL_A"
run transfer A4 --as alice --to bob --node "$URL_A"
sleep 0.5
run show A4 --node "$URL_B"
run show A4 --node "$URL_C"

header "T12 Awaria wezla A, transfer przez B, powrot A"
"$ROOT/scripts/stop-node.sh" A --kill
run transfer A4 --as bob --to charlie --node "$URL_B"
run show A4 --node "$URL_C"
"$ROOT/scripts/start-node.sh" A
note "czekamy na synchronizacje wezla A"
wait_for_sync
run show A4 --node "$URL_A"
run cluster

header "T13 Konfliktujace operacje T1: A5 -> Bob, T2: A5 -> Charlie"
run issue --to alice --spot P-12 --date 2026-11-09 --label A5
sleep 0.5
run sign transfer A5 --as alice --to bob --out "$OPS/t13-bob.json"
run sign transfer A5 --as alice --to charlie --out "$OPS/t13-charlie.json"
note "wysylamy obie operacje jednoczesnie przez dwa rozne wezly (A i B)"
"$BIN_CLI" submit "$OPS/t13-bob.json" --node "$URL_A" > "$OPS/t13-a.out" 2>&1 &
"$BIN_CLI" submit "$OPS/t13-charlie.json" --node "$URL_B" > "$OPS/t13-b.out" 2>&1 &
wait
echo; echo "--- T1 przez wezel A"; cat "$OPS/t13-a.out"
echo; echo "--- T2 przez wezel B"; cat "$OPS/t13-b.out"
sleep 0.5
run show A5 --node "$URL_A"
run show A5 --node "$URL_B"
run show A5 --node "$URL_C"

header "T14 Partycja A | B,C i zbieznosc stanu"
note "A5 ma juz nowego wlasciciela po T13, wiec T14 uzywa nowej rezerwacji A6 -> Alice"
run issue --to alice --spot P-14 --date 2026-11-10 --label A6
sleep 0.5
run sign transfer A6 --as alice --to bob --out "$OPS/t14-bob.json"
run sign transfer A6 --as alice --to charlie --out "$OPS/t14-charlie.json"
run show A6 --node "$URL_A"
run show A6 --node "$URL_B"
run show A6 --node "$URL_C"
"$ROOT/scripts/partition.sh" A
note "T1 (A6 -> Bob) do wezla A, T2 (A6 -> Charlie) do wezla B"
"$BIN_CLI" submit "$OPS/t14-bob.json" --node "$URL_A" > "$OPS/t14-a.out" 2>&1 &
"$BIN_CLI" submit "$OPS/t14-charlie.json" --node "$URL_B" > "$OPS/t14-b.out" 2>&1 &
wait
echo; echo "--- T1 przez wezel A (mniejszosc)"; cat "$OPS/t14-a.out"
echo; echo "--- T2 przez wezel B (wiekszosc)"; cat "$OPS/t14-b.out"
note "widoki podczas partycji"
run owner A6 --node "$URL_A"
run owner A6 --node "$URL_B"
run owner A6 --node "$URL_C"
"$ROOT/scripts/heal.sh"
note "czekamy na zakonczenie synchronizacji"
wait_for_sync
run show A6 --node "$URL_A"
run show A6 --node "$URL_B"
run show A6 --node "$URL_C"
run cluster
echo
echo "\$ ./verify --db data/A/ledger.db,data/B/ledger.db,data/C/ledger.db --asset A6"
"$BIN_VERIFY" --operator-key "@$OPERATOR_KEY" --db "$DATA/A/ledger.db,$DATA/B/ledger.db,$DATA/C/ledger.db" --asset A6 || true

echo
echo "demo finished; cluster is still running (scripts/stop-cluster.sh to stop it)"
