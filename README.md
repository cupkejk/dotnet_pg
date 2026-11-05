# Parking Ledger

System zarządzania cyfrowymi aktywami. Projekt z przedmiotu *Kryptowaluty i technologie blockchain*.

Aktywem jest **rezerwacja miejsca parkingowego**, czyli prawo do skorzystania z jednego miejsca
w jednym dniu (np. „P-17, 2026-11-05”). Operator parkingu wydaje rezerwacje. Posiadacz może
przekazać ją innej osobie, a przy wjeździe przez szlaban rezerwacja zostaje wykorzystana (REDEEM).

Realizujemy **ścieżkę A: własny system rozproszony**. Są to trzy niezależne węzły, każdy z własną
bazą SQLite, które uzgadniają jeden stan za pomocą własnej implementacji algorytmu Raft.
Nie korzystamy z żadnego blockchaina.

## Model danych

| pole      | opis                                                            |
|-----------|-----------------------------------------------------------------|
| `id`      | UUID rezerwacji                                                 |
| `owner`   | klucz publiczny posiadacza (ECDSA P-256, base64)                |
| `status`  | `ACTIVE` albo `REDEEMED`                                        |
| `spot`    | numer miejsca, np. `P-17`                                       |
| `date`    | dzień rezerwacji                                                |
| `version` | liczba wykonanych operacji; następna operacja musi mieć ten nonce |

Operacje:
- `ISSUE`: może ją podpisać tylko operator parkingu.
- `TRANSFER`: wymaga podpisu aktualnego posiadacza i statusu `ACTIVE`.
- `REDEEM`: wymaga podpisu aktualnego posiadacza i statusu `ACTIVE`. Właściciel zostaje zapisany.

## Architektura

```
  wallet użytkownika (~/.parking-wallet)          ./verify  (niezależny weryfikator)
  klucze prywatne alice/bob/charlie/operator       czyta podpisany log z pliku bazy,
              |                                    sprawdza hashe + podpisy, odtwarza stan
              |  podpisana operacja (JSON)
              v
   ./parking (CLI)  --HTTP-->  dowolny węzeł  --(przekazanie do lidera)-->  lider Raft
                                                                              |
              +---------------------- AppendEntries / RequestVote ------------+
              |                               |                               |
        węzeł A :5001                   węzeł B :5002                   węzeł C :5003
        data/A/ledger.db                data/B/ledger.db                data/C/ledger.db
        (log Raft + widok)              (log Raft + widok)              (log Raft + widok)
```

- **`src/Ledger.Core`** zawiera domenę, podpisy, deterministyczną maszynę stanów (`LedgerState`),
  log z łańcuchem hashy i portfel kluczy.
- **`src/Ledger.Node`** to węzeł: serwer HTTP (`HttpListener`), Raft (`Raft/RaftNode.cs`)
  i trwały stan w SQLite (`Storage/SqliteStore.cs`).
- **`src/Ledger.Cli`** to klient `parking`: portfel, podpisywanie i wysyłanie operacji, odczyt stanu.
- **`src/Ledger.Verifier`** to niezależny weryfikator podpisanego logu.
- **`tests/Ledger.Tests`** zawiera testy jednostkowe i testy klastra Raft uruchamianego w jednym procesie.

Każda operacja trafia do replikowanego logu. Wpis jest zatwierdzony (*committed*) dopiero wtedy,
gdy zapisała go większość węzłów (2 z 3). Każdy węzeł stosuje zatwierdzone wpisy w tej samej
kolejności do tej samej deterministycznej maszyny stanów, więc wszystkie węzły mają identyczny stan.

## Wymagania

- .NET SDK 10 (`dotnet --version`), na Arch Linux: `sudo pacman -S dotnet-sdk`
- `bash` i `curl` (skrypty działają również wywoływane z fish/zsh)
- wolne porty 5001–5003

Runtime ASP.NET nie jest potrzebny, bo serwer HTTP korzysta z samego `System.Net.HttpListener`.

## Uruchomienie

```bash
scripts/build.sh            # kompilacja (Release)
dotnet test                 # testy jednostkowe i testy klastra

scripts/reset.sh            # czysty stan: usuwa dane węzłów (klucze w portfelu zostają)
scripts/setup-users.sh      # klucze: operator, alice, bob, charlie (pyta o hasło każdego) + data/operator.pub
scripts/start-cluster.sh    # uruchamia węzły A, B, C i czeka na wybór lidera
./parking cluster           # stan klastra: rola, term, lider, commit, hash logu
```

Pełny scenariusz T1–T14 wykonuje się automatycznie poleceniem:

```bash
scripts/demo.sh             # cały scenariusz
scripts/demo.sh --step      # z pauzą (Enter) przed każdym testem
```

Pozostałe skrypty:

| skrypt                         | działanie                                                   |
|--------------------------------|-------------------------------------------------------------|
| `scripts/stop-node.sh A`       | zatrzymuje węzeł (`--kill` symuluje awarię przez SIGKILL)   |
| `scripts/start-node.sh A`      | uruchamia węzeł ponownie, sam dogania stan klastra          |
| `scripts/partition.sh A`       | odcina węzeł A od reszty (partycja `A \| B,C`)              |
| `scripts/heal.sh`              | przywraca komunikację między wszystkimi węzłami             |
| `scripts/status.sh`            | to samo co `./parking cluster`                              |
| `scripts/stop-cluster.sh`      | zatrzymuje wszystkie węzły                                  |

Węzeł można też uruchomić ręcznie:

```bash
src/Ledger.Node/bin/Release/net10.0/Ledger.Node --id A --port 5001 --data data/A \
    --operator-key @data/operator.pub \
    --peers B=http://127.0.0.1:5002,C=http://127.0.0.1:5003
```

## Klient `./parking`

Rezerwacje można wskazywać po UUID albo po lokalnej etykiecie nadanej przy wydaniu (`--label A1`).
Domyślnie klient łączy się z węzłem A, a inny węzeł wybiera się opcją `--node http://127.0.0.1:5002`.
Wynik każdej operacji to `SUCCESS`, `REJECTED` (naruszenie reguł) albo `FAILED` (brak zatwierdzenia,
np. brak większości).

```bash
./parking issue --to alice --spot P-17 --date 2026-11-05 --label A1   # podpisuje operator
./parking show A1                      # pełny stan
./parking owner A1                     # tylko właściciel
./parking transfer A1 --as alice --to bob
./parking redeem A1 --as bob
./parking history A1                   # ISSUE / TRANSFER / REDEEM w kolejności
./parking assets                       # wszystkie rezerwacje

# podpisane operacje w plikach (T7, T8, T13, T14)
./parking sign transfer A2 --as alice --to bob --out op.json
./parking submit op.json               # wysłanie dokładnie tej samej treści i podpisu
./parking transfer A2 --from alice --to bob --unsigned     # bez podpisu
./parking transfer A2 --from alice --as charlie --to bob   # podpis innego użytkownika
```

Klucz prywatny każdego użytkownika jest zapisany w portfelu zaszyfrowany jego hasłem
(PKCS#8, AES-256, PBKDF2-SHA256). Klient pyta o hasło przy każdym podpisie. W skryptach
hasło można podać zmienną `PARKING_PASSWORD_<UŻYTKOWNIK>`, np. `PARKING_PASSWORD_ALICE`.
`scripts/demo.sh` używa haseł demonstracyjnych (`alice-demo-pass` itd.), o ile te zmienne nie są ustawione.

Katalog portfela można zmienić zmienną `PARKING_WALLET` albo opcją `--wallet`, a katalog danych
węzłów zmienną `PARKING_DATA`.

## Scenariusz T1–T14

Przed oceną: `scripts/reset.sh && scripts/setup-users.sh && scripts/start-cluster.sh`.
Oznaczenia A1–A6 to etykiety nadawane opcją `--label` i zapisywane w `labels.json` portfela,
więc powiązanie etykieta → UUID widać w każdym wyniku.

| test | polecenia | oczekiwany wynik |
|------|-----------|------------------|
| T1 | `./parking issue --to alice --spot P-17 --date 2026-11-05 --label A1`, `./parking show A1` | SUCCESS, owner alice, ACTIVE |
| T2 | `./parking owner A1` | alice |
| T3 | `./parking transfer A1 --as alice --to bob`, `./parking show A1` | SUCCESS, owner bob, ACTIVE |
| T4 | `./parking transfer A1 --as charlie --to charlie`, `./parking show A1` | REJECTED, owner bob, ACTIVE |
| T5 | `./parking redeem A1 --as bob`, `./parking show A1` | SUCCESS, owner bob, REDEEMED |
| T6 | `./parking redeem A1 --as bob`, `./parking transfer A1 --as bob --to charlie` (po każdym `show A1`) | oba REJECTED, bob, REDEEMED |
| T7 | `issue --to alice --label A2`; `transfer A2 --from alice --to bob --unsigned`; `transfer A2 --from alice --as charlie --to bob`; `sign transfer A2 --as alice --to bob --out t7.json`; `submit t7.json` | dwa REJECTED (A2 u alice), potem SUCCESS (A2 u boba) |
| T8 | `./parking submit t7.json` | REJECTED (replay), A2 nadal u boba |
| T9 | `issue --to alice --label A3`; `transfer A3 --as alice --to bob`; `transfer A3 --as bob --to charlie`; `redeem A3 --as charlie`; `history A3` | 4 wpisy w kolejności, charlie, REDEEMED |
| T10 | `./verify --db data/A/ledger.db,data/B/ledger.db,data/C/ledger.db --asset A3` | każde źródło: łańcuch VALID, charlie, REDEEMED; „all sources agree” |
| T11 | `issue --to alice --label A4 --node :5001`; `transfer A4 --as alice --to bob --node :5001`; `show A4 --node :5002`; `show A4 --node :5003` | B i C: bob, ACTIVE |
| T12 | `scripts/stop-node.sh A --kill`; `transfer A4 --as bob --to charlie --node :5002`; `show A4 --node :5003`; `scripts/start-node.sh A`; `show A4 --node :5001` | SUCCESS mimo awarii; A po restarcie: charlie, ACTIVE |
| T13 | `issue --to alice --label A5`; `sign transfer A5 --as alice --to bob --out t1.json`; `sign transfer A5 --as alice --to charlie --out t2.json`; `submit t1.json --node :5001` i równolegle `submit t2.json --node :5002` | dokładnie jedna SUCCESS, druga REJECTED (stale nonce) |
| T14 | nowa rezerwacja `--label A6` dla alice, dwie operacje jak w T13; `scripts/partition.sh A`; `submit t1.json --node :5001`; `submit t2.json --node :5002`; `scripts/heal.sh`; `./parking cluster` | po scaleniu wszystkie węzły: ten sam właściciel i ten sam hash logu |

(`:5001` oznacza `http://127.0.0.1:5001`.) W T14 używamy nowej rezerwacji A6, bo A5 po T13 ma już
nowego właściciela, a T14 wymaga stanu początkowego „A5 → Alice” na wszystkich węzłach.

## Jak spełniamy wymagania

| wymaganie | realizacja | kod |
|-----------|------------|-----|
| R1 | `ISSUE` tworzy rezerwację z nowym UUID, status `ACTIVE`; tylko operator | `Core/State/LedgerState.cs` |
| R2 | `GET /assets/{id}/owner`, `./parking owner` | `Node/NodeApi.cs` |
| R3, R4 | transfer wymaga podpisu aktualnego właściciela; odrzucony nie zmienia stanu | `LedgerState.Validate` |
| R5, R6 | `REDEEM` zmienia status i zachowuje właściciela; dla `REDEEMED` każda operacja jest odrzucana | `LedgerState` |
| R7 | podpis ECDSA P-256 nad kanoniczną treścią operacji; klucz prywatny tylko w pliku portfela użytkownika (`~/.parking-wallet/<user>.key.json`), zaszyfrowany hasłem użytkownika, więc bez hasła nie odczyta go nawet administrator maszyny; węzły znają wyłącznie klucze publiczne | `Core/Crypto/KeyPair.cs`, `Core/Domain/SignedOperation.cs`, `Core/Wallet/WalletStore.cs` |
| R8 | każda operacja ma unikalne `opId` i `nonce` równy wersji aktywa; powtórka jest odrzucana | `LedgerState.Validate` |
| R9 | historia: typ, id aktywa, nadawca, odbiorca, podpisujący, `opId`, indeks logu | `Core/State/HistoryEntry.cs`, `GET /assets/{id}/history` |
| R10 | `Ledger.Verifier` czyta surowy podpisany log (z plików baz węzłów, wyeksportowanego pliku JSON albo `GET /log`), sprawdza łańcuch hashy SHA-256 i każdy podpis, po czym sam odtwarza stan. Nie korzysta z tabel stanu węzła. Przy kilku źródłach porównuje je: log zmieniony jest `INVALID`, krótszy (zaległy albo obcięty, np. bez ostatniego REDEEM) jest `BEHIND`, a inna historia jest `DIVERGED` | `src/Ledger.Verifier` |
| R11 | 3 węzły, każdy z własnym plikiem SQLite i własnym API; log replikowany przez Raft | `Node/Raft/RaftNode.cs`, `Node/Storage/SqliteStore.cs` |
| R12 | awaria jednego węzła nie blokuje większości (2/3); po restarcie węzeł odtwarza zatwierdzony stan z dysku i automatycznie dogania lidera (AppendEntries z cofaniem po konflikcie) | `RaftNode`, `scripts/stop-node.sh`, `scripts/start-node.sh` |
| R13 | konfliktujące operacje mają ten sam nonce; log Raft ustala jedną kolejność, więc pierwsza zatwierdzona wygrywa, a druga jest deterministycznie odrzucana na każdym węźle | `LedgerState.Validate`, `RaftNode.SubmitAsync` |
| R14 | zatwierdzić można tylko w części z większością; mniejszość nie zatwierdza nic, a jej niezatwierdzone wpisy są po scaleniu zastępowane logiem lidera. Pre-Vote zapobiega zakłóceniom przez węzeł wracający z izolacji | `RaftNode` (`HandleAppendEntries`, `StartPreVote`), `NetworkGuard.cs` |

Wszystkie mechanizmy (replikacja, wybór lidera, zatwierdzanie większością, synchronizacja,
rozstrzyganie konfliktów) są zaimplementowane w tym repozytorium, bez zewnętrznych bibliotek
konsensusu. Jedyna zależność zewnętrzna to `Microsoft.Data.Sqlite`.

Weryfikator może też zapisać log do pliku (`--save log.json`) i sprawdzić go później bez dostępu
do węzłów (`--file log.json`). `scripts/demo.sh` pokazuje w T10, że ręczna zmiana jednego wpisu
w takim pliku daje `hash chain: BROKEN`.

Partycja jest symulowana w warstwie sieciowej węzła (`POST /admin/partition`): węzeł odrzuca
ruch Raft i przekazywane żądania od zablokowanych węzłów i sam do nich nie wysyła.

## API węzła

| metoda i ścieżka              | opis                                              |
|-------------------------------|---------------------------------------------------|
| `POST /ops`                   | wysłanie podpisanej operacji (follower przekazuje ją liderowi) |
| `GET /assets`                 | wszystkie rezerwacje                              |
| `GET /assets/{id}`            | stan rezerwacji                                   |
| `GET /assets/{id}/owner`      | właściciel i status                               |
| `GET /assets/{id}/history`    | historia operacji                                 |
| `GET /log`                    | zatwierdzony log z podpisami i hashami            |
| `GET /status`                 | rola Raft, term, lider, commit index, hash logu   |
| `POST /raft/vote`, `POST /raft/append` | RPC między węzłami                       |
| `GET/POST/DELETE /admin/partition` | symulacja partycji                           |

## Struktura repozytorium

```
src/Ledger.Core/        domena, podpisy, maszyna stanów, log, portfel
src/Ledger.Node/        węzeł: HTTP, Raft, SQLite
src/Ledger.Cli/         klient ./parking
src/Ledger.Verifier/    niezależny weryfikator ./verify
tests/Ledger.Tests/     testy
scripts/                uruchamianie klastra, awarie, partycje, demo
data/                   stan węzłów, logi i pidy (tworzony przy uruchomieniu, poza repo)
```
