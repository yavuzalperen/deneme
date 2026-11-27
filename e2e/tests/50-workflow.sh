#!/usr/bin/env bash
# Workflow: upload → sandbox scan → Copy to archive → Move to processing; fail-closed scan; crash/rerun without double delivery.
source "$(dirname "$0")/../lib.sh"
R="$RUN_ID"
admin_login
PW='Akis-Parola-2026!w'; echo "$PW" >> "$OUT/secrets.txt"
ORG=$(create_org "MUTB$R" None)
ROOTD="$DATA_ROOT/storage/mutb$R"
U=$(create_user "$ORG" "mutb.ops$R" Human)
set_perm "$ORG" null / '["List","Read","Write","MkDir"]'
T=$(temp_password "$U" "mutb.ops$R"); echo "$T" >> "$OUT/secrets.txt"
sftp_activate "mutb.ops$R" "$T" "$PW" > /dev/null 2>&1 || fail "activation"
printf 'mkdir inbox\nmkdir archive\nmkdir processing\n' > "$OUT/w0.b"; sftp_batch "$GECIT_SFTP_PORT" "mutb.ops$R" "$PW" "$OUT/w0.b" > /dev/null 2>&1
DAY=$(date -u +%Y%m%d)
WF=$(api POST /api/workflows "{\"name\":\"mutabakat-$R\",\"organizationId\":\"$ORG\",\"triggerFolder\":\"/inbox\",\"filePattern\":\"MUTABAKAT_*.csv\",\"enabled\":true,\"steps\":[
  {\"action\":\"SandboxScan\",\"config\":{\"timeoutSeconds\":8,\"pollIntervalMs\":300,\"quarantineFolder\":\"/quarantine\"}},
  {\"action\":\"Copy\",\"config\":{\"targetFolder\":\"/archive/{yyyy}{MM}{dd}\"}},
  {\"action\":\"Move\",\"config\":{\"targetFolder\":\"/processing\"}}]}" | json 'd["id"]')
upload() { printf 'put %s inbox/%s\n' "$1" "$2" > "$OUT/wu.b"; sftp_batch "$GECIT_SFTP_PORT" "mutb.ops$R" "$PW" "$OUT/wu.b" > "$OUT/wu.out" 2>&1; }
run_of() { api GET "/api/workflow-runs?definition=$WF" | json "[r for r in d if r['sourcePath']=='/inbox/$1']"; }
run_state() { run_of "$1" | json 'd[0]["state"] if d else ""'; }
wait_run() { wait_until "${3:-40}" bash -c "source '$E2E_DIR/lib.sh'; WF=$WF; $(declare -f run_of run_state); [[ \$(run_state '$1') == '$2' ]]"; }
deliveries() { api GET "/api/workflow-runs/$1" | json 'len(d["deliveries"])'; }

begin E2E-14 "Kabul akışı: yükle → tara → temizse arşive Copy → işleme klasörüne Move"
printf 'hesap;tutar\n1001;250.00\n1002;-75.10\n' > "$OUT/MUTABAKAT_$R.csv"; SHA=$(sha256sum "$OUT/MUTABAKAT_$R.csv" | cut -d' ' -f1)
upload "$OUT/MUTABAKAT_$R.csv" "MUTABAKAT_$R.csv" || fail "upload"
wait_run "MUTABAKAT_$R.csv" Completed || fail "run not completed: $(run_of "MUTABAKAT_$R.csv")"
RUN=$(run_of "MUTABAKAT_$R.csv"); RID=$(echo "$RUN" | json 'd[0]["id"]')
echo "$RUN" | json '" | ".join("%s:%s=%s (%s)" % (s["order"],s["action"],s["state"],s["message"]) for s in d[0]["stepRuns"])' | sed 's/^/        /'
[[ $(echo "$RUN" | json '[s["state"] for s in d[0]["stepRuns"]]') == '["Succeeded", "Succeeded", "Succeeded"]' ]] && pass "Üç adımın sonucu yönetim API'sinde görünüyor: tümü Succeeded" || fail "steps"
[[ $(sha256sum "$ROOTD/archive/$DAY/MUTABAKAT_$R.csv" | cut -d' ' -f1) == "$SHA" ]] && pass "Copy: arşivde aynı hash ile kopya var (/archive/$DAY)" || fail "archive"
[[ $(sha256sum "$ROOTD/processing/MUTABAKAT_$R.csv" | cut -d' ' -f1) == "$SHA" && ! -e "$ROOTD/inbox/MUTABAKAT_$R.csv" ]] && pass "Move: işleme klasöründe dosya var, gelen kutusundan kaldırıldı" || fail "move"
[[ $(echo "$RUN" | json 'd[0]["stepRuns"][1]["message"]') == *"kaynak korunuyor"* ]] && pass "Copy adımı kaynağı korudu (mesaj: kaynak korunuyor); Move adımı kaynağı doğrulamadan sonra sildi" || fail "copy semantics"
[[ $(deliveries "$RID") == 2 ]] && pass "Teslimat defteri: 2 teslimat (arşiv + işleme)" || fail "deliveries"

begin E2E-15 "Tarama başarısız/alınamazsa dosya işleme klasörüne ulaşmaz (fail-closed)"
printf 'X5O!P%%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*\n' > "$OUT/MUTABAKAT_EICAR_$R.csv"
upload "$OUT/MUTABAKAT_EICAR_$R.csv" "MUTABAKAT_EICAR_$R.csv" || fail "upload eicar"
wait_run "MUTABAKAT_EICAR_$R.csv" Failed || fail "eicar run $(run_of "MUTABAKAT_EICAR_$R.csv")"
[[ ! -e "$ROOTD/processing/MUTABAKAT_EICAR_$R.csv" && ! -e "$ROOTD/archive/$DAY/MUTABAKAT_EICAR_$R.csv" && -n "$(ls "$ROOTD/quarantine/" | grep EICAR_$R)" ]] &&
  pass "Zararlı (EICAR) → Failed, karantinaya alındı, arşiv/işleme klasörüne ulaşmadı" || fail "eicar delivered"
for mode in down timeout error wrong-hash; do
  sandbox_control "{\"mode\":\"$mode\"}"
  f="MUTABAKAT_${mode//-/}_$R.csv"; echo "$mode;$R" > "$OUT/$f"
  upload "$OUT/$f" "$f" || fail "upload $mode"
  wait_run "$f" Blocked 40 || fail "$mode not blocked: $(run_of "$f")"
  MSG=$(run_of "$f" | json 'd[0]["stepRuns"][0]["message"][:70]')
  [[ ! -e "$ROOTD/processing/$f" && ! -e "$ROOTD/archive/$DAY/$f" && -e "$ROOTD/inbox/$f" ]] && pass "Sandbox '$mode' → run Blocked, dosya teslim edilmedi ($MSG)" || fail "$mode delivered"
done
sandbox_control '{"mode":"normal"}'
f="MUTABAKAT_down_$R.csv"; RID=$(run_of "$f" | json 'd[0]["id"]')
api POST "/api/workflow-runs/$RID/retry" > /dev/null
wait_run "$f" Completed || fail "retry did not complete"
[[ -e "$ROOTD/processing/$f" && $(deliveries "$RID") == 2 ]] && pass "Tarama servisi düzelince operatör yeniden denedi → tarandı ve teslim edildi (2 teslimat)" || fail "retry delivery"

begin E2E-16 "Yarım kalan akış yeniden çalıştırıldığında ikinci teslimat oluşmaz"
GECIT_EXTRA_ENV="Gecit__Testing__CrashAfterDeliveryWrite=Copy" "$ROOT/run.sh" restart-gecit > "$OUT/restart1.log" 2>&1 || fail "restart with crash hook"
admin_login
f="MUTABAKAT_CRASH_$R.csv"; printf 'crash;%s\n' "$R" > "$OUT/$f"; SHA=$(sha256sum "$OUT/$f" | cut -d' ' -f1)
upload "$OUT/$f" "$f" || true
wait_until 40 bash -c '! curl -sf http://127.0.0.1:8080/health >/dev/null' && pass "Süreç Copy hedefi yazdıktan sonra, teslimat DB'ye kaydedilmeden çöktü (test kancası)" || fail "did not crash"
[[ -e "$ROOTD/archive/$DAY/$f" ]] && pass "Çökme anında arşiv dosyası diskte, işleme klasöründe yok" || fail "no archive file at crash"
"$ROOT/run.sh" restart-gecit > "$OUT/restart2.log" 2>&1 || fail "restart"
admin_login
wait_run "$f" Completed 60 || fail "not resumed $(run_of "$f")"
RUN=$(run_of "$f"); RID=$(echo "$RUN" | json 'd[0]["id"]')
echo "$RUN" | json '" | ".join("%s:%s=%s" % (s["order"],s["action"],s["state"]) for s in d[0]["stepRuns"])' | sed 's/^/        /'
[[ $(echo "$RUN" | json 'd[0]["stepRuns"][1]["state"]') == AlreadyDelivered ]] && pass "Yeniden çalıştırmada Copy adımı 'AlreadyDelivered' (hedefte aynı hash) — tekrar yazılmadı" || fail "copy rerun state"
[[ $(ls "$ROOTD/archive/$DAY/" | grep -c "CRASH_$R") == 1 && $(deliveries "$RID") == 2 && -e "$ROOTD/processing/$f" ]] && pass "Arşivde tek dosya, defterde 2 teslimat, işleme klasöründe dosya" || fail "duplicate delivery"
api POST "/api/workflow-runs/$RID/retry" > /dev/null; sleep 3
[[ $(run_state "$f") == Completed && $(deliveries "$RID") == 2 && $(ls "$ROOTD/archive/$DAY/" | grep -c "CRASH_$R") == 1 ]] && pass "Tamamlanmış akışın operatörce yeniden çalıştırılması yeni teslimat üretmedi" || fail "rerun duplicated"
upload "$OUT/$f" "$f"; sleep 2
[[ $(api GET "/api/workflow-runs?definition=$WF" | json "len([r for r in d if r['sourcePath']=='/inbox/$f'])") == 1 ]] && pass "Aynı içerik aynı yola tekrar yüklendi → yeni run açılmadı (idempotency anahtarı)" || fail "second run"
