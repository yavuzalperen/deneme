#!/usr/bin/env bash
# Inbound SFTP (partner → bank) with the standard OpenSSH sftp client.
source "$(dirname "$0")/../lib.sh"
R="$RUN_ID"
admin_login
PW='Sftp-Parola-2026!z'; echo "$PW" >> "$OUT/secrets.txt"
BIG_MB="${BIG_MB:-512}"
activate_user() { local t; t=$(temp_password "$1" "$2"); echo "$t" >> "$OUT/secrets.txt"; sftp_activate "$2" "$t" "$PW" > "$OUT/act-$2.log" 2>&1; }

begin E2E-01 "Gelen transfer, ${BIG_MB} MB akış halinde, SHA-256 doğrulaması"
ORG=$(create_org "GAMA$R" None)
U=$(create_user "$ORG" "gama.ops$R" Human)
set_perm "$ORG" null / '["List","Read","Write","MkDir","Delete","Rename"]'
activate_user "$U" "gama.ops$R" || fail "activation failed"
BIG="$OUT/big-$R.bin"
head -c $((BIG_MB * 1024 * 1024)) /dev/urandom > "$BIG"
LOCAL_SHA=$(sha256sum "$BIG" | cut -d' ' -f1)
GPID=$(cat "$ROOT/data/pids/gecit.pid")
RSS_BEFORE=$(awk '/VmRSS/{print $2}' /proc/$GPID/status)
( peak=0; while kill -0 $$ 2>/dev/null; do r=$(awk '/VmRSS/{print $2}' /proc/$GPID/status 2>/dev/null || echo 0); (( r > peak )) && peak=$r && echo $peak > "$OUT/rss-peak"; sleep 0.2; done ) &
MON=$!
printf 'mkdir inbox\nput %s inbox/big.bin\nget inbox/big.bin %s.back\n' "$BIG" "$BIG" > "$OUT/b01"
START=$SECONDS
sftp_batch "$GECIT_SFTP_PORT" "gama.ops$R" "$PW" "$OUT/b01" > "$OUT/b01.out" 2>&1 || fail "sftp failed: $(tail -3 "$OUT/b01.out")"
DUR=$((SECONDS - START)); kill $MON 2>/dev/null || true
BACK_SHA=$(sha256sum "$BIG.back" | cut -d' ' -f1)
SERVER=$(api GET "/api/transfers?user=gama.ops$R&take=5")
UP_SHA=$(echo "$SERVER" | json "[t['sha256'] for t in d if t['operation']=='Upload'][0]")
DOWN_SHA=$(echo "$SERVER" | json "[t['sha256'] for t in d if t['operation']=='Download'][0]")
[[ "$LOCAL_SHA" == "$UP_SHA" ]] && pass "Yükleme: sunucu SHA-256 = yerel SHA-256 ($LOCAL_SHA)" || fail "upload sha $UP_SHA != $LOCAL_SHA"
[[ "$LOCAL_SHA" == "$BACK_SHA" && "$DOWN_SHA" == "$LOCAL_SHA" ]] && pass "İndirme: geri alınan dosya ve sunucu indirme hash'i aynı" || fail "download sha mismatch"
PEAK=$(cat "$OUT/rss-peak" 2>/dev/null || echo 0)
pass "${BIG_MB} MB yükle+indir ${DUR}s; sunucu RSS önce $((RSS_BEFORE/1024)) MB, tepe $((PEAK/1024)) MB (dosya belleğe alınmadı)"
(( PEAK - RSS_BEFORE < BIG_MB * 1024 / 2 )) || fail "memory grew by more than half the file size"
rm -f "$BIG" "$BIG.back"

begin E2E-03 "Partner izolasyonu ve klasör/işlem yetkisi"
ORG2=$(create_org "DLTA$R" None)
U2=$(create_user "$ORG2" "dlta.ops$R" Human)
U3=$(create_user "$ORG2" "dlta.read$R" Human)
set_perm "$ORG2" "$U2" / '["List","Read","Write","MkDir","Delete","Rename"]'
set_perm "$ORG2" "$U3" / '["List","Read"]'
activate_user "$U2" "dlta.ops$R" || fail "activation u2"
activate_user "$U3" "dlta.read$R" || fail "activation u3"
echo "secret of GAMA $R" > "$OUT/secret.txt"
printf 'put %s inbox/secret.txt\n' "$OUT/secret.txt" > "$OUT/b03a"
sftp_batch "$GECIT_SFTP_PORT" "gama.ops$R" "$PW" "$OUT/b03a" > /dev/null 2>&1 || fail "gama upload"
printf 'ls -la /\nls ../gama%s\nget ../gama%s/inbox/secret.txt %s/stolen1\nget /../../gama%s/inbox/secret.txt %s/stolen2\nget ../../storage/gama%s/inbox/secret.txt %s/stolen3\n' \
  "$R" "$R" "$OUT" "$R" "$OUT" "$R" "$OUT" > "$OUT/b03b"
sftp_batch "$GECIT_SFTP_PORT" "dlta.ops$R" "$PW" "$OUT/b03b" > "$OUT/b03b.out" 2>&1 || true
[[ ! -e "$OUT/stolen1" && ! -e "$OUT/stolen2" && ! -e "$OUT/stolen3" ]] && pass "Başka kurumun dosyasına ../ ve mutlak yol ile erişilemedi" || fail "isolation broken"
grep -q "gama$R" "$OUT/b03b.out" && grep -q "secret" "$OUT/b03b.out" && fail "listing leaked" || pass "Kök listesinde başka kurum görünmüyor"
printf 'put %s ro.txt\n' "$OUT/secret.txt" > "$OUT/b03c"
sftp_batch "$GECIT_SFTP_PORT" "dlta.read$R" "$PW" "$OUT/b03c" > "$OUT/b03c.out" 2>&1 || true
grep -qi "permission denied" "$OUT/b03c.out" && pass "Yalnızca List/Read yetkili kullanıcı yükleme yapamadı" || fail "readonly upload allowed: $(cat "$OUT/b03c.out")"
[[ $(api GET "/api/audit?type=AccessDenied&user=dlta.read$R" | json 'len(d)') -ge 1 ]] && pass "Yetki reddi audit'e yazıldı" || fail "no audit"

begin E2E-04 "Yarım kalan yükleme teslim edilmez"
head -c $((40 * 1024 * 1024)) /dev/urandom > "$OUT/partial.bin"
printf 'put %s inbox/partial.bin\n' "$OUT/partial.bin" > "$OUT/b04"
( SSHPASS="$PW" exec sshpass -e sftp "${SSH_OPTS[@]}" -oPreferredAuthentications=password -l 8000 -P "$GECIT_SFTP_PORT" -b "$OUT/b04" "gama.ops$R@127.0.0.1" > "$OUT/b04.out" 2>&1 ) &
P=$!
wait_until 20 bash -c "source '$E2E_DIR/lib.sh'; api GET '/api/transfers?user=gama.ops$R&file=partial.bin' | json 'len(d)' | grep -q 1" || fail "transfer did not start"
sleep 3
pkill -KILL -P $P 2>/dev/null; kill -KILL $P 2>/dev/null; pkill -KILL -f "partial.bin" 2>/dev/null || true
wait_until 20 bash -c "source '$E2E_DIR/lib.sh'; [[ \$(api GET '/api/transfers?user=gama.ops$R&file=partial.bin' | json 'd[0][\"result\"]') == Incomplete ]]" || fail "not marked incomplete"
T=$(api GET "/api/transfers?user=gama.ops$R&file=partial.bin" | json 'd[0]')
pass "İstemci yükleme ortasında öldürüldü → transfer Incomplete ($(echo "$T" | json 'str(d["bytes"])') bayt alınmıştı, hedef 41943040)"
[[ ! -e "$DATA_ROOT/storage/gama$R/inbox/partial.bin" ]] && pass "Hedef klasörde yarım dosya yok" || fail "partial file visible"
[[ -z "$(ls "$DATA_ROOT/staging" 2>/dev/null | grep -v '^$' || true)" ]] && pass "Hazırlık alanı temizlendi" || fail "staging leftovers: $(ls "$DATA_ROOT/staging")"
printf 'ls inbox\n' > "$OUT/b04b"; sftp_batch "$GECIT_SFTP_PORT" "gama.ops$R" "$PW" "$OUT/b04b" 2>&1 | grep -q partial && fail "listed" || pass "SFTP listesinde görünmüyor"

begin E2E-20 "Operasyon: transfer kurum, dosya, yön, zaman ve sonuçla bulunur"
FROM=$(date -u -d '-1 hour' +%Y-%m-%dT%H:%M:%SZ)
Q="/api/transfers?org=$ORG&file=secret.txt&direction=Inbound&result=Success&from=$FROM"
N=$(api GET "$Q" | json 'len(d)')
[[ "$N" == 1 ]] && pass "Filtre (kurum+dosya+yön+zaman+sonuç) tek kaydı buldu: $(api GET "$Q" | json 'd[0]["organizationCode"]+" "+d[0]["path"]+" "+d[0]["username"]+" "+d[0]["result"]')" || fail "found $N"
[[ $(api GET "/api/transfers?org=$ORG&result=Incomplete" | json 'len(d)') -ge 1 ]] && pass "Sonuç filtresi (Incomplete) çalışıyor" || fail "result filter"
