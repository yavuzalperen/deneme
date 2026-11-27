#!/usr/bin/env bash
# First activation and password policy: SFTP (keyboard-interactive and `passwd`), web, SSH-key service accounts.
source "$(dirname "$0")/../lib.sh"
R="$RUN_ID"
admin_login
ALLP='["List","Read","Write","Delete","Rename","MkDir"]'
NEWPW='Aktif-Parola-2026!k'; echo "$NEWPW" >> "$OUT/secrets.txt"
printf 'ls\nput %s a.txt\n' "$OUT/results.txt" > "$OUT/act.b"

begin E2E-11 "Doğrudan SFTP kullanıcısı: geçici parola (tek kullanımlık), zorunlu değişim, passwd komutu"
POL=$(api GET /api/password-policy)
[[ $(echo "$POL" | json 'd["isSample"]') == True ]] && pass "Etkin politika örnek test profili olarak işaretli: $(echo "$POL" | json 'd["name"]')" || fail "policy not marked sample"
ORG=$(create_org "ACTV$R" None); set_perm "$ORG" null / "$ALLP"
U=$(create_user "$ORG" "actv.a$R" Human)
RESP=$(api POST "/api/users/$U/temporary-password" '{"channel":"sms"}')
echo "$RESP" | grep -qiE '"password"|Geçici parola' && fail "API returned the password" || pass "Geçici parola API yanıtında yok (yalnızca kanal ve süre): $RESP"
T=$(grep '^Geçici parola:' "$(ls -t "$DATA_ROOT"/outbox/_900000000000-* | head -1)" | sed 's/^Geçici parola: //'); echo "$T" >> "$OUT/secrets.txt"
[[ ${#T} -ge 12 ]] && pass "Geçici parola SMS kanalıyla iletildi (dev outbox), uzunluk ${#T}" || fail "no temp pw"
sftp_batch "$GECIT_SFTP_PORT" "actv.a$R" "$T" "$OUT/act.b" > "$OUT/act1.out" 2>&1 || true
grep -qi "permission denied" "$OUT/act1.out" && [[ $(api GET "/api/transfers?user=actv.a$R" | json 'len(d)') == 0 ]] &&
  pass "Geçici parolayla 'password' yöntemiyle girişte dosya erişimi yok (ls/put reddedildi)" || fail "access with temp pw: $(cat "$OUT/act1.out")"
api GET "/api/audit?type=AccessDenied&user=actv.a$R" | grep -q PasswordChangeRequired && pass "Red nedeni audit'te: PasswordChangeRequired" || fail "audit reason"
expect -c "
  set timeout 30
  spawn ssh -p $GECIT_SFTP_PORT -oStrictHostKeyChecking=no -oUserKnownHostsFile=/dev/null -oLogLevel=ERROR -oPreferredAuthentications=password actv.a$R@127.0.0.1 passwd
  expect \"password:\" { send -- \"$T\r\" }
  expect \"Gecici veya mevcut parola:\" { send -- \"$T\r\" }
  expect \"Yeni parola:\" { send -- \"zayif\r\" }
  expect \"(tekrar):\" { send -- \"zayif\r\" }
  expect eof
" > "$OUT/passwd1.out" 2>&1 || true
grep -q "Parola degistirilemedi" "$OUT/passwd1.out" && pass "Politika ihlali reddedildi: $(grep -o 'Parola degistirilemedi.*' "$OUT/passwd1.out" | head -1 | cut -c1-120)" || fail "weak accepted: $(cat "$OUT/passwd1.out")"
expect -c "
  set timeout 30
  spawn ssh -p $GECIT_SFTP_PORT -oStrictHostKeyChecking=no -oUserKnownHostsFile=/dev/null -oLogLevel=ERROR -oPreferredAuthentications=password actv.a$R@127.0.0.1 passwd
  expect \"password:\" { send -- \"$T\r\" }
  expect \"Gecici veya mevcut parola:\" { send -- \"$T\r\" }
  expect \"Yeni parola:\" { send -- \"$NEWPW\r\" }
  expect \"(tekrar):\" { send -- \"$NEWPW\r\" }
  expect eof
" > "$OUT/passwd2.out" 2>&1 || true
grep -q "Parola degistirildi" "$OUT/passwd2.out" && pass "ssh ... passwd ile parola değişimi tamamlandı (standart OpenSSH istemcisi)" || fail "passwd failed: $(cat "$OUT/passwd2.out")"
sftp_batch "$GECIT_SFTP_PORT" "actv.a$R" "$NEWPW" "$OUT/act.b" > "$OUT/act2.out" 2>&1 && ! grep -qi denied "$OUT/act2.out" && pass "Yeni parola ile dosya erişimi açıldı" || fail "$(cat "$OUT/act2.out")"
sftp_batch "$GECIT_SFTP_PORT" "actv.a$R" "$T" "$OUT/act.b" > "$OUT/act3.out" 2>&1 && fail "temp pw reused" || pass "Kullanılmış geçici parola tekrar kabul edilmedi (tek kullanım)"
U2=$(create_user "$ORG" "actv.b$R" Human); T2=$(temp_password "$U2" "actv.b$R"); echo "$T2" >> "$OUT/secrets.txt"
sftp_activate "actv.b$R" "$T2" "$NEWPW" > "$OUT/act-ki.out" 2>&1 && pass "Keyboard-interactive aktivasyon: 'sftp kullanici@host' geçici + yeni parolayı sorup oturumu açtı" || fail "KI activation"
T3=$(temp_password "$U2" "actv.b$R"); echo "$T3" >> "$OUT/secrets.txt"
sftp_activate "actv.b$R" "$T3" "$NEWPW" > "$OUT/act-hist.out" 2>&1 || true
grep -q "son 5 parolanizdan" "$OUT/act-hist.out" && pass "Parola geçmişi: önceki parola yeniden kullanılamadı" || fail "history not enforced: $(tail -5 "$OUT/act-hist.out")"

begin E2E-12 "Web girişi: geçici parola → zorunlu değişim → geçiş (web kanalı) → dosya erişimi"
ORGW=$(create_org "WEBX$R" PerUser); set_perm "$ORGW" null / "$ALLP"
LW="webx_a$R"; "$E2E_DIR/os-user.sh" add legacy "$LW" "Leg-W-2026!$R" >/dev/null; echo "Leg-W-2026!$R" >> "$OUT/secrets.txt"
UW=$(create_user "$ORGW" "webx.a$R" Human); map_legacy "$UW" "$LW"
TW=$(temp_password "$UW" "webx.a$R"); echo "$TW" >> "$OUT/secrets.txt"
J="$OUT/portal.cookies"; P() { curl -sS -b "$J" -c "$J" -H 'Content-Type: application/json' -H 'X-Gecit-Csrf: 1' "$@"; }
L=$(P -d "{\"username\":\"webx.a$R\",\"password\":\"$TW\"}" "$GECIT_HTTP/portal/api/login")
[[ $(echo "$L" | json 'd["mustChangePassword"]') == True ]] && pass "Portal girişi geçici parola ile: mustChangePassword=true" || fail "$L"
C=$(P -o /dev/null -w '%{http_code}' "$GECIT_HTTP/portal/api/files?path=/")
[[ "$C" == 403 ]] && pass "Parola değişmeden dosya listesi 403" || fail "files $C"
E=$(P -o "$OUT/w.err" -w '%{http_code}' -d '{"newPassword":"kisa"}' "$GECIT_HTTP/portal/api/change-password")
[[ "$E" == 400 ]] && pass "Zayıf parola reddedildi: $(cat "$OUT/w.err" | cut -c1-120)" || fail "weak web pw $E"
[[ $(P -o /dev/null -w '%{http_code}' -d "{\"newPassword\":\"$NEWPW\"}" "$GECIT_HTTP/portal/api/change-password") == 200 ]] && pass "Parola web'de değiştirildi" || fail "change"
wait_until 30 bash -c "[[ \$(source '$E2E_DIR/lib.sh'; cutover_state_for 'webx.a$R') == Completed ]]" || fail "web cutover"
[[ $(api GET /api/cutovers | json "[c['channel'] for c in d if c['triggerUsername']=='webx.a$R'][0]") == web ]] && pass "Geçiş web kanalından tetiklendi ve tamamlandı" || fail "channel"
[[ $(P -o /dev/null -w '%{http_code}' "$GECIT_HTTP/portal/api/files?path=/") == 200 ]] && pass "Eski erişim kapandıktan ve parola değiştikten sonra web dosya erişimi açık" || fail "files after"
echo "web upload $R" > "$OUT/web.txt"
curl -sS -b "$J" -H 'X-Gecit-Csrf: 1' -F "file=@$OUT/web.txt" "$GECIT_HTTP/portal/api/upload?folder=/" | grep -q sha256 && pass "Portal yüklemesi (hash ile)" || fail "upload"
printf 'put %s upload/x.txt\n' "$OUT/web.txt" > "$OUT/w.b"
SSHPASS="Leg-W-2026!$R" sshpass -e sftp "${SSH_OPTS[@]}" -P "$LEGACY_SFTP_PORT" -b "$OUT/w.b" "$LW@127.0.0.1" > /dev/null 2>&1 && fail "legacy still open" || pass "Eski SFTP erişimi kapalı"

begin E2E-13 "SSH anahtarlı servis hesabı: ayrı aktivasyon (dört göz)"
ORGS=$(create_org "SVCX$R" None); set_perm "$ORGS" null / "$ALLP"
US=$(create_user "$ORGS" "svcx.batch$R" Service)
rm -f "$OUT/k$R" "$OUT/k$R.pub"; ssh-keygen -q -t ecdsa -b 256 -N '' -f "$OUT/k$R"
ssh-keygen -q -t ed25519 -N '' -f "$OUT/ed$R" <<< y >/dev/null 2>&1 || true
api POST "/api/users/$US/keys" "{\"publicKey\":\"$(cat "$OUT/ed$R.pub")\"}" | grep -q UnsupportedKeyType && pass "ed25519 anahtarı açık hata ile reddedildi (bilinen kısıt)" || fail "ed25519"
api POST "/api/users/$US/keys" "{\"publicKey\":\"$(cat "$OUT/k$R.pub")\"}" >/dev/null
FP=$(ssh-keygen -lf "$OUT/k$R.pub" | awk '{print $2}')
api POST "/api/users/$US/temporary-password" '{"channel":"email"}' | grep -q "Servis hesapları" && pass "Servis hesabına geçici parola verilemez" || fail "temp for service"
sftp_key "$GECIT_SFTP_PORT" "svcx.batch$R" "$OUT/k$R" "$OUT/act.b" > "$OUT/s1.out" 2>&1 && fail "pending service logged in" || pass "Onaysız (PendingActivation) servis hesabı anahtarla giriş yapamadı"
api POST "/api/users/$US/approve-activation" "{\"fingerprint\":\"$FP\"}" | grep -q "403\|Dört göz\|Forbidden" || [[ $(curl -s -o /dev/null -w '%{http_code}' -b "$ADMIN_JAR" -H 'Content-Type: application/json' -H 'X-Gecit-Csrf: 1' -d "{\"fingerprint\":\"$FP\"}" "$GECIT_HTTP/api/users/$US/approve-activation") == 403 ]] && pass "Hesabı oluşturan yönetici onaylayamadı (rol/dört göz)" || fail "creator approved"
approver_api POST "/api/users/$US/approve-activation" '{"fingerprint":"SHA256:yanlis"}' | grep -q "eşleşmiyor" && pass "Yanlış parmak izi ile onay reddedildi" || fail "wrong fp approved"
approver_api POST "/api/users/$US/approve-activation" "{\"fingerprint\":\"$FP\"}" | grep -q Active && pass "Onaylayıcı parmak izini teyit ederek aktive etti" || fail "approve"
sftp_key "$GECIT_SFTP_PORT" "svcx.batch$R" "$OUT/k$R" "$OUT/act.b" > "$OUT/s2.out" 2>&1 && pass "Servis hesabı anahtarla bağlanıp dosya yükledi" || fail "$(cat "$OUT/s2.out")"
[[ $(api GET "/api/audit?type=LoginSuccess&user=svcx.batch$R" | json 'd[0]["channel"]') == sftp-key ]] && pass "Giriş kanalı sftp-key olarak kaydedildi" || fail "channel"
