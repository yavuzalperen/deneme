#!/usr/bin/env bash
# Cutover: first successful login closes legacy access (two running OpenSSH-protocol SFTP servers + OpenSSH sftp client).
source "$(dirname "$0")/../lib.sh"
source "$(dirname "$0")/../legacy.sh"
R="$RUN_ID"
admin_login
ALLP='["List","Read","Write","Delete","Rename","MkDir"]'
NEWPW='Yeni-Parola-2026!q'
echo "$NEWPW" >> "$OUT/secrets.txt"
echo "payload $R $(date)" > "$OUT/payload.txt"
closures_for() { curl -s "$CLOSER_HTTP/_closures" | json "[c for c in d if '$1' in c['subjects']]"; }
cutover_rec() { api GET /api/cutovers | json "[c for c in d if c['triggerUsername']=='$1']"; }
legacy_user() { "$E2E_DIR/os-user.sh" add legacy "$1" "$2" >/dev/null; echo "$2" >> "$OUT/secrets.txt"; }
activate() { # USERID USERNAME  (first login = SFTP keyboard-interactive activation, no file operation)
  local t; t=$(temp_password "$1" "$2"); echo "$t" >> "$OUT/secrets.txt"
  sftp_activate "$2" "$t" "$NEWPW" > "$OUT/activate-$2.log" 2>&1
}

# ------------------------------------------------------------------------------------------------
begin E2E-06 "Kritik test: kullanıcı bazlı geçiş — A eski sistemde açık oturumdayken yeni sisteme ilk kez bağlanır, dosya işlemi yapmaz"
ORG=$(create_org "ACME$R" PerUser); set_perm "$ORG" null / "$ALLP"
LA="acme_a$R"; LB="acme_b$R"; legacy_user "$LA" "Leg-A-2026!$R"; legacy_user "$LB" "Leg-B-2026!$R"
UA=$(create_user "$ORG" "acme.a$R" Human); UB=$(create_user "$ORG" "acme.b$R" Human)
map_legacy "$UA" "$LA"; map_legacy "$UB" "$LB"

legacy_open SA "$LA" "Leg-A-2026!$R"; legacy_open SB "$LB" "Leg-B-2026!$R"
legacy_put_open SA "$OUT/payload.txt" before-a.txt "$LA" && pass "A'nın eski sistemdeki açık oturumu çalışıyor (geçiş öncesi)" || fail "A legacy session not working"
legacy_put_open SB "$OUT/payload.txt" before-b.txt "$LB" && pass "B'nin eski sistemdeki açık oturumu çalışıyor" || fail "B legacy session not working"

[[ -z "$(cutover_rec "acme.a$R" | json 'd and d[0]["id"] or ""')" ]] || fail "cutover existed before login"
activate "$UA" "acme.a$R" || fail "A activation/login failed: $(tail -5 "$OUT/activate-acme.a$R.log")"
pass "A yeni sisteme ilk kez bağlandı (SFTP keyboard-interactive, yalnızca giriş; put/get yok)"
TRANSFERS_A=$(api GET "/api/transfers?user=acme.a$R" | json 'len(d)')
[[ "$TRANSFERS_A" == "0" ]] && pass "A'nın hiç transfer kaydı yok (dosya yüklemedi/indirmedi)" || fail "A has transfers: $TRANSFERS_A"
wait_until 30 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'acme.a$R') == Completed ]]" || fail "cutover not completed: $(cutover_rec "acme.a$R")"
REC=$(cutover_rec "acme.a$R")
pass "Geçiş otomatik tetiklendi ve tamamlandı: $(echo "$REC" | json 'd[0]["channel"]+" kanal, tetik "+d[0]["triggeredAt"]+", tamamlanma "+d[0]["completedAt"]')"
SUBJ=$(closures_for "$LA" | json 'd[0]["subjects"]')
[[ "$SUBJ" == "[\"$LA\"]" ]] && pass "Kapatma isteği yalnızca A'nın eski kimliğini içeriyor: $SUBJ" || fail "unexpected subjects $SUBJ"

# A's first file operation on the new system (allowed only now)
printf 'put %s inbox-a.txt\n' "$OUT/payload.txt" > "$OUT/a-first.b"
sftp_batch "$GECIT_SFTP_PORT" "acme.a$R" "$NEWPW" "$OUT/a-first.b" > "$OUT/a-first.out" 2>&1 && pass "Yeni sistemde A'nın ilk dosya işlemine izin verildi" || fail "A first op failed: $(cat "$OUT/a-first.out")"
FIRST_OP=$(api GET "/api/transfers?user=acme.a$R" | json 'd[-1]["startedAt"]')
COMPLETED=$(echo "$REC" | json 'd[0]["completedAt"]')
python3 -c "import sys;from datetime import datetime as D;f=lambda s:D.fromisoformat(s.rstrip('Z')[:26]);sys.exit(0 if f('$FIRST_OP')>f('$COMPLETED') else 1)" &&
  pass "Sıralama: eski sistem kapatma doğrulaması ($COMPLETED) < yeni sistemdeki ilk dosya işlemi ($FIRST_OP)" || fail "ordering violated"

# At this point A must have no file access on the legacy system: neither via the open session nor via a new connection
if legacy_put_open SA "$OUT/payload.txt" after-a.txt "$LA"; then fail "A's old open session could still upload"; fi
legacy_alive SA && fail "A's old sftp session is still alive" || pass "A'nın eski açık oturumu sonlandırıldı; dosya işlemi yapamadı (after-a.txt yok)"
if legacy_put_new "$LA" "Leg-A-2026!$R" "$OUT/payload.txt" after-a-new.txt; then fail "A could open a new legacy connection"; fi
grep -qiE "permission denied|closed" "$OUT/legacy-new.out" && pass "A'nın eski sisteme yeni bağlantı denemesi reddedildi: $(tr '\n' ' ' < "$OUT/legacy-new.out" | cut -c1-80)" || fail "unexpected: $(cat "$OUT/legacy-new.out")"

# B (same organization, per-user scope) keeps working
legacy_put_open SB "$OUT/payload.txt" after-b.txt "$LB" && legacy_alive SB && pass "B'nin eski açık oturumu çalışmaya devam ediyor" || fail "B's open session was affected"
legacy_put_new "$LB" "Leg-B-2026!$R" "$OUT/payload.txt" after-b-new.txt && pass "B eski sisteme yeni bağlantı açabiliyor" || fail "B new legacy connection failed"
[[ -z "$(cutover_rec "acme.b$R" | json 'd and d[0]["id"] or ""')" ]] && pass "B için geçiş kaydı yok" || fail "B got a cutover"
legacy_close SA; legacy_close SB

# ------------------------------------------------------------------------------------------------
begin E2E-07 "Kurum bazlı geçiş: kuruma eşli tüm kullanıcı ve servis hesapları kapanır"
ORGB=$(create_org "BETA$R" PerOrganization); set_perm "$ORGB" null / "$ALLP"
LX="beta_x$R"; LS="beta_svc$R"; legacy_user "$LX" "Leg-X-2026!$R"; legacy_user "$LS" "Leg-S-2026!$R"
UX=$(create_user "$ORGB" "beta.x$R" Human); US=$(create_user "$ORGB" "beta.svc$R" Service)
map_legacy "$UX" "$LX"; map_legacy "$US" "$LS"
rm -f "$OUT/svc_$R" "$OUT/svc_$R.pub"; ssh-keygen -q -t ecdsa -b 384 -N '' -f "$OUT/svc_$R"
api POST "/api/users/$US/keys" "{\"publicKey\":\"$(cat "$OUT/svc_$R.pub")\"}" >/dev/null
FP=$(ssh-keygen -lf "$OUT/svc_$R.pub" | awk '{print $2}')
approver_api POST "/api/users/$US/approve-activation" "{\"fingerprint\":\"$FP\"}" >/dev/null
legacy_open SX "$LX" "Leg-X-2026!$R"; legacy_open SS "$LS" "Leg-S-2026!$R"
activate "$UX" "beta.x$R" || fail "beta.x activation failed"
wait_until 30 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'beta.x$R') == Completed ]]" || fail "org cutover not completed"
SUBJ=$(closures_for "$LX" | json 'sorted(d[0]["subjects"])')
[[ "$SUBJ" == "$(python3 -c "import json;print(json.dumps(sorted(['$LX','$LS'])))")" ]] && pass "Kurum kapsamı: kapatma isteği insan + servis hesabını içeriyor $SUBJ" || fail "subjects $SUBJ"
if legacy_put_open SX "$OUT/payload.txt" after-x.txt "$LX"; then fail "beta_x open session could upload"; fi
if legacy_put_open SS "$OUT/payload.txt" after-s.txt "$LS"; then fail "beta_svc open session could upload"; fi
! legacy_alive SX && ! legacy_alive SS && pass "Kurumdaki insan ve servis hesabının eski açık oturumları sonlandı; dosya yükleyemediler" || fail "org legacy sessions alive"
legacy_put_new "$LS" "Leg-S-2026!$R" "$OUT/payload.txt" svc-new.txt && fail "service legacy still open" || pass "Servis hesabının eski sisteme yeni bağlantısı reddedildi"
printf 'put %s svc.txt\n' "$OUT/payload.txt" > "$OUT/svc.b"
sftp_key "$GECIT_SFTP_PORT" "beta.svc$R" "$OUT/svc_$R" "$OUT/svc.b" > "$OUT/svc.out" 2>&1 && pass "Servis hesabı (SSH anahtarı) aynı kurum kaydıyla yeni sistemde dosya yükledi" || fail "svc upload failed $(cat "$OUT/svc.out")"
[[ $(api GET /api/cutovers | json "len([c for c in d if c['organizationId']=='$ORGB'])") == 1 ]] && pass "Kurum için tek geçiş kaydı" || fail "multiple org records"
legacy_close SX; legacy_close SS

# ------------------------------------------------------------------------------------------------
begin E2E-08 "Eski sistem kapatmayı tamamladıktan sonra yanıt kaybolur: geçiş beklemede kalır, tekrar uygulanmaz"
ORGC=$(create_org "CHAR$R" PerUser); set_perm "$ORGC" null / "$ALLP"
LC="char_a$R"; legacy_user "$LC" "Leg-C-2026!$R"
UC=$(create_user "$ORGC" "char.a$R" Human); map_legacy "$UC" "$LC"
legacy_open SC "$LC" "Leg-C-2026!$R"
closer_control '{"dropResponses":1,"failGets":5}'
activate "$UC" "char.a$R" || fail "activation failed"
wait_until 20 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'char.a$R') != Triggered ]]"
ST=$(cutover_state_for "char.a$R")
[[ "$ST" == "ClosureRequested" ]] && pass "Yanıt kayboldu → durum ClosureRequested (Completed değil): $(cutover_rec "char.a$R" | json 'd[0]["lastError"][:90]')" || fail "state $ST"
if legacy_put_open SC "$OUT/payload.txt" after-c.txt "$LC"; then fail "char_a open session could upload"; fi
! legacy_alive SC && [[ $(closures_for "$LC" | json 'd[0]["status"]') == completed ]] && pass "Eski sistem kapatmayı uygulamıştı (status=completed, açık oturum sonlandı) ama yanıt Geçit'e ulaşmadı" || fail "closer did not apply"
printf 'ls\nput %s pending.txt\n' "$OUT/payload.txt" > "$OUT/c.b"
sftp_batch "$GECIT_SFTP_PORT" "char.a$R" "$NEWPW" "$OUT/c.b" > "$OUT/c.out" 2>&1 || true
[[ $(cutover_state_for "char.a$R") != Completed ]] || fail "completed too early for this check"
grep -qi "permission denied" "$OUT/c.out" && [[ $(api GET "/api/transfers?user=char.a$R" | json 'len(d)') == 0 ]] &&
  pass "Beklemedeyken yeni sistemde dosya erişimi reddedildi: $(grep -i denied "$OUT/c.out" | head -1)" || fail "unexpected $(cat "$OUT/c.out")"
printf 'put %s after-ok.txt\n' "$OUT/payload.txt" > "$OUT/c.b"
wait_until 60 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'char.a$R') == Completed ]]" || fail "never completed"
CL=$(closures_for "$LC")
[[ $(echo "$CL" | json 'len(d)') == 1 && $(echo "$CL" | json 'd[0]["applyCount"]') == 1 ]] && pass "Durum sorgusuyla tamamlandı; eski sistemde kapatma tek kez uygulandı (closures=1, applyCount=1, attempts=$(cutover_rec "char.a$R" | json 'd[0]["attempts"]'))" || fail "duplicate closure $CL"
sftp_batch "$GECIT_SFTP_PORT" "char.a$R" "$NEWPW" "$OUT/c.b" > "$OUT/c2.out" 2>&1 && pass "Doğrulamadan sonra dosya erişimi açıldı" || fail "still denied"
legacy_close SC; closer_control '{"dropResponses":0,"failGets":0}'

# ------------------------------------------------------------------------------------------------
begin E2E-09 "Eşzamanlı ilk girişler tek geçiş kaydı ve tek kapatma üretir"
ORGD=$(create_org "DELT$R" None); set_perm "$ORGD" null / "$ALLP"
LD="delt_a$R"; legacy_user "$LD" "Leg-D-2026!$R"
UD=$(create_user "$ORGD" "delt.a$R" Human)
activate "$UD" "delt.a$R" || fail "activation failed"   # org not yet in cutover scope
map_legacy "$UD" "$LD"
api PUT "/api/organizations/$ORGD" '{"cutoverMode":"PerUser"}' >/dev/null
printf 'pwd\n' > "$OUT/d.b"
for i in $(seq 10); do sftp_batch "$GECIT_SFTP_PORT" "delt.a$R" "$NEWPW" "$OUT/d.b" > "$OUT/d$i.out" 2>&1 & done
wait
wait_until 30 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'delt.a$R') == Completed ]]" || fail "not completed"
N=$(cutover_rec "delt.a$R" | json 'len(d)'); CL=$(closures_for "$LD")
[[ "$N" == 1 && $(echo "$CL" | json 'len(d)') == 1 && $(echo "$CL" | json 'd[0]["applyCount"]') == 1 ]] &&
  pass "10 eşzamanlı giriş → 1 geçiş kaydı, 1 kapatma, applyCount=1" || fail "records=$N closures=$CL"

# ------------------------------------------------------------------------------------------------
begin E2E-10 "Başarısız giriş geçiş başlatmaz; kilitlenme kanaldan bağımsız"
ORGE=$(create_org "EPS$R" None); set_perm "$ORGE" null / "$ALLP"
LE="eps_a$R"; legacy_user "$LE" "Leg-E-2026!$R"
UE=$(create_user "$ORGE" "eps.a$R" Human)
activate "$UE" "eps.a$R" || fail "activation failed"
map_legacy "$UE" "$LE"; api PUT "/api/organizations/$ORGE" '{"cutoverMode":"PerUser"}' >/dev/null
for i in 1 2 3; do sftp_batch "$GECIT_SFTP_PORT" "eps.a$R" "Yanlis-Parola-$i!" "$OUT/d.b" > /dev/null 2>&1 && fail "wrong password accepted"; done
sleep 2
[[ $(cutover_rec "eps.a$R" | json 'len(d)') == 0 ]] && pass "3 hatalı SFTP girişi sonrası geçiş kaydı yok" || fail "cutover after failed login"
legacy_put_new "$LE" "Leg-E-2026!$R" "$OUT/payload.txt" still.txt && pass "Eski erişim açık kaldı" || fail "legacy closed after failed login"
curl -s -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' -H 'X-Gecit-Csrf: 1' -d "{\"username\":\"eps.a$R\",\"password\":\"Yanlis-Web-4!\"}" "$GECIT_HTTP/portal/api/login" | grep -q 401 || fail "web wrong pw"
sftp_batch "$GECIT_SFTP_PORT" "eps.a$R" "Yanlis-Parola-5!" "$OUT/d.b" > /dev/null 2>&1 || true
if sftp_batch "$GECIT_SFTP_PORT" "eps.a$R" "$NEWPW" "$OUT/d.b" > "$OUT/e.out" 2>&1; then fail "locked account accepted correct password"; fi
pass "5 hatalı deneme (4 SFTP + 1 web) → hesap kilitlendi; doğru parola da reddedildi"
[[ $(api GET "/api/audit?type=AccountLocked&user=eps.a$R" | json 'len(d)') -ge 1 ]] && pass "Audit: AccountLocked" || fail "no AccountLocked audit"
[[ $(cutover_rec "eps.a$R" | json 'len(d)') == 0 ]] && pass "Kilitli girişte de geçiş başlamadı" || fail "cutover on locked"
api POST "/api/users/$UE/unlock" >/dev/null
sftp_batch "$GECIT_SFTP_PORT" "eps.a$R" "$NEWPW" "$OUT/d.b" > /dev/null 2>&1 || fail "login after unlock"
wait_until 30 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'eps.a$R') == Completed ]]" && pass "İlk başarılı girişte geçiş başladı ve tamamlandı" || fail "no cutover after success"

# ------------------------------------------------------------------------------------------------
begin E2E-18 "Geçiş beklemedeyken Geçit yeniden başlatılır: mükerrer işlem yok"
ORGF=$(create_org "FOX$R" PerUser); set_perm "$ORGF" null / "$ALLP"
LF="fox_a$R"; legacy_user "$LF" "Leg-F-2026!$R"
UF=$(create_user "$ORGF" "fox.a$R" Human); map_legacy "$UF" "$LF"
closer_control '{"dropResponses":1,"failGets":100000}'
activate "$UF" "fox.a$R" || fail "activation failed"
wait_until 20 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'fox.a$R') != Triggered ]]"
[[ $(cutover_state_for "fox.a$R") == ClosureRequested ]] || fail "not pending"
"$ROOT/run.sh" restart-gecit > "$OUT/restart.log" 2>&1 || fail "restart failed"
admin_login
[[ $(cutover_state_for "fox.a$R") == ClosureRequested ]] && pass "Yeniden başlatma sonrası kayıt DB'de beklemede (ClosureRequested)" || fail "state lost"
closer_control '{"failGets":0}'
wait_until 60 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'fox.a$R') == Completed ]]" || fail "not resumed"
CL=$(closures_for "$LF")
[[ $(cutover_rec "fox.a$R" | json 'len(d)') == 1 && $(echo "$CL" | json 'len(d)') == 1 && $(echo "$CL" | json 'd[0]["applyCount"]') == 1 ]] &&
  pass "Yeni süreç aynı closureId ile devam etti: 1 kayıt, 1 kapatma, applyCount=1" || fail "duplicate after restart $CL"
closer_control '{"dropResponses":0,"failGets":0}'
