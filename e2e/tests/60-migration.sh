#!/usr/bin/env bash
# Migration tool: preview, identity/folder mapping, bulk import, generated Copy/Move workflow steps, error report,
# reconciliation, idempotent second run, move-mode file transfer.
source "$(dirname "$0")/../lib.sh"
R="$RUN_ID"
admin_login
source "$ROOT/data/.env.local"
SA="${GECIT_SA_PASSWORD}"; [[ -f /var/opt/mssql/.gecit-sa ]] && SA=$(cat /var/opt/mssql/.gecit-sa)
export ConnectionStrings__Gecit="${GECIT_SQL:-Server=127.0.0.1,1433;Database=Gecit;User Id=sa;Password=$SA;TrustServerCertificate=True;Encrypt=False}"
export Gecit__DataRoot="$DATA_ROOT"
MIG="dotnet $ROOT/src/Gecit.Migrate/bin/Release/net10.0/Gecit.Migrate.dll"
EXP="$OUT/export-$R"; REP="$OUT/mig-reports-$R"
rm -rf "$EXP" "$REP"; cp -r "$ROOT/samples/legacy-export" "$EXP"
# per-run unique identities so the suite can be repeated against the same database
find "$EXP" -maxdepth 1 -type f \( -name '*.csv' -o -name '*.json' \) -exec sed -i -e "s/mig_/m${R}_/g" -e "s/LEG-ORG-/LEG${R}-ORG-/g" \
  -e "s/ACMEMIG/ACMEMIG${R}/g; s/BETAMIG/BETAMIG${R}/g; s/acmemig/acmemig${R}/g; s/betamig/betamig${R}/g" {} +
for d in "$EXP"/files/LEG-ORG-*; do mv "$d" "${d/LEG-ORG-/LEG${R}-ORG-}"; done
count() { api GET "$1" | json "$2"; }

begin E2E-17 "Migration: önizleme → içe aktarım → otomatik Copy/Move adımları → hata raporu → mutabakat → tekrar çalıştırma"
JOBS=$(($(wc -l < "$EXP/jobs.csv") - 1))
$MIG preview --export "$EXP" --mapping "$EXP/mapping.json" --files --report-dir "$REP" > "$OUT/mig-preview.out" 2>&1 || fail "preview: $(tail -5 "$OUT/mig-preview.out")"
grep '^PREVIEW' "$OUT/mig-preview.out" | sed 's/^/        /'
[[ $(api GET /api/organizations | json "len([o for o in d if o['code']=='ACMEMIG$R'])") == 0 ]] && pass "Önizleme veritabanına yazmadı" || fail "preview wrote"
$MIG import --export "$EXP" --mapping "$EXP/mapping.json" --files --report-dir "$REP" > "$OUT/mig-import1.out" 2>&1 || fail "import: $(tail -5 "$OUT/mig-import1.out")"
grep '^IMPORT' "$OUT/mig-import1.out" | sed 's/^/        /'
ACME=$(api GET /api/organizations | json "[o['id'] for o in d if o['code']=='ACMEMIG$R'][0]")
BETA=$(api GET /api/organizations | json "[o['id'] for o in d if o['code']=='BETAMIG$R'][0]")
[[ $(api GET /api/organizations | json "[o['cutoverMode'] for o in d if o['code']=='BETAMIG$R'][0]") == PerOrganization ]] && pass "Kurum eşlemesi: LEG${R}-ORG-01→ACMEMIG$R (PerUser), LEG${R}-ORG-02→BETAMIG$R (PerOrganization)" || fail "org map"
U=$(api GET "/api/users?org=$ACME")
[[ $(echo "$U" | json "sorted(u['username'] for u in d)") == "[\"ali.acmemig$R\", \"ayse.acmemig$R\", \"svc.acmemig$R.batch\"]" ]] && pass "Kimlik eşlemesi: m${R}_ali→ali.acmemig$R vb.; tümü PendingActivation" || fail "users $(echo "$U" | json "[u['username'] for u in d]")"
[[ $(echo "$U" | json "set(u['status'] for u in d)=={'PendingActivation'} and all(u['legacyIdentities'] for u in d)") == True ]] && pass "Eski kimlik eşlemeleri (cutover kapsamı için) oluşturuldu" || fail "legacy ids"
[[ $(echo "$U" | json "len([k for u in d for k in u['keys']])") == 2 ]] && pass "SSH public key'ler içe aktarıldı (ECDSA-384 + RSA-3072)" || fail "keys"
WFS=$(api GET "/api/workflows?org=$ACME")
NW=$(echo "$WFS" | json 'len(d)'); NS=$(echo "$WFS" | json 'sum(len(w["steps"]) for w in d)')
NCOPY=$(echo "$WFS" | json 'sum(1 for w in d for s in w["steps"] if s["action"]=="Copy")'); NMOVE=$(echo "$WFS" | json 'sum(1 for w in d for s in w["steps"] if s["action"]=="Move")')
[[ "$NW" == 50 && "$NCOPY" == 100 && "$NMOVE" == 50 ]] && pass "Manifestten $NW workflow / $NS adım üretildi (Copy=$NCOPY, Move=$NMOVE, +SandboxScan); operatör adım girmedi" || fail "workflows=$NW copy=$NCOPY move=$NMOVE"
echo "$WFS" | json 'd[0]["triggerFolder"]+"/"+d[0]["filePattern"]+": "+" > ".join(s["action"] for s in d[0]["steps"])' | sed 's/^/        örnek: /'
ERR=$(ls -t "$REP"/errors-*.csv | head -1)
for code in UnmappedOrganization NoContactChannel UnsupportedKeyType InvalidKey UnknownAccount InvalidPermission UnmappedPath UnsupportedAction ConflictingMoves; do
  grep -q ",$code," "$ERR" || fail "error report lacks $code"
done
pass "Hatalı kayıt raporu: $(($(wc -l < "$ERR") - 1)) satır, kodlar: UnmappedOrganization NoContactChannel UnsupportedKeyType InvalidKey UnknownAccount InvalidPermission UnmappedPath UnsupportedAction ConflictingMoves"
[[ $(sha256sum "$DATA_ROOT/storage/acmemig$R/in/izmir/MUTABAKAT_20261121.csv" | cut -d' ' -f1) == $(sha256sum "$EXP/files/LEG${R}-ORG-01/home/acme/in/izmir/MUTABAKAT_20261121.csv" | cut -d' ' -f1) ]] && pass "Dosyalar eşlenmiş yola hash doğrulamasıyla kopyalandı" || fail "files"
$MIG reconcile --export "$EXP" --mapping "$EXP/mapping.json" --report-dir "$REP" > "$OUT/mig-rec1.out" 2>&1 && pass "Mutabakat: $(grep '^RECONCILE' "$OUT/mig-rec1.out" | tr '\n' ' ')" || fail "reconcile: $(cat "$OUT/mig-rec1.out")"
BEFORE="$(api GET "/api/users?org=$ACME" | json 'len(d)') $(api GET "/api/workflows?org=$ACME" | json 'sum(len(w["steps"]) for w in d)') $(api GET "/api/permissions?org=$ACME" | json 'len(d)')"
$MIG import --export "$EXP" --mapping "$EXP/mapping.json" --files --report-dir "$REP" > "$OUT/mig-import2.out" 2>&1 || fail "import2"
grep '^IMPORT' "$OUT/mig-import2.out" | sed 's/^/        2. çalıştırma: /'
AFTER="$(api GET "/api/users?org=$ACME" | json 'len(d)') $(api GET "/api/workflows?org=$ACME" | json 'sum(len(w["steps"]) for w in d)') $(api GET "/api/permissions?org=$ACME" | json 'len(d)')"
grep '^IMPORT' "$OUT/mig-import2.out" | grep -qE 'create=[1-9]|update=[1-9]' && fail "second run changed something"
[[ "$BEFORE" == "$AFTER" ]] && pass "Aynı manifest ikinci kez: tüm kayıtlar 'unchanged'; hesap/adım/yetki sayıları aynı ($AFTER)" || fail "$BEFORE != $AFTER"

begin E2E-17b "Migration Move kipi: hedef bütünlüğü doğrulanmadan kaynak silinmez"
python3 - "$EXP/mapping.json" <<'PY'
import json,sys; p=sys.argv[1]; m=json.load(open(p)); m["fileMode"]="move"; json.dump(m,open(p,"w"))
PY
printf 'tasinacak;%s\n' "$R" > "$EXP/files/LEG${R}-ORG-02/home/beta/out/TASINACAK.csv"
SRC_SHA=$(sha256sum "$EXP/files/LEG${R}-ORG-02/home/beta/out/TASINACAK.csv" | cut -d' ' -f1)
$MIG import --export "$EXP" --mapping "$EXP/mapping.json" --files --report-dir "$REP" > "$OUT/mig-move.out" 2>&1 || fail "move import"
[[ ! -e "$EXP/files/LEG${R}-ORG-02/home/beta/out/TASINACAK.csv" && $(sha256sum "$DATA_ROOT/storage/betamig$R/out/TASINACAK.csv" | cut -d' ' -f1) == "$SRC_SHA" ]] &&
  pass "Move: hedef hash doğrulandı, ardından kaynak silindi" || fail "move semantics"
$MIG reconcile --export "$EXP" --mapping "$EXP/mapping.json" --report-dir "$REP" > "$OUT/mig-rec2.out" 2>&1 && grep -q "OK (kaynak taşındı)" "$(ls -t "$REP"/reconcile-*.csv | head -1)" &&
  pass "Mutabakat taşınan dosyayı defterden doğruladı (OK, kaynak taşındı)" || fail "reconcile after move $(cat "$OUT/mig-rec2.out")"
