#!/usr/bin/env bash
# Outbound SFTP (bank → partner) with SSH.NET client against a real OpenSSH partner server (:2224); host key pinning.
source "$(dirname "$0")/../lib.sh"
R="$RUN_ID"
admin_login
PARTNER_PW='Partner-In-2026!'; echo "$PARTNER_PW" >> "$OUT/secrets.txt"
PARTNER_FP=$(ssh-keygen -lf "$ROOT/data/partner/ssh_host_ecdsa_key.pub" | awk '{print $2}')
LEGACY_FP=$(ssh-keygen -lf "$ROOT/data/legacy/ssh_host_ecdsa_key.pub" | awk '{print $2}')
PHOME=/srv/gecit-partner/partner_in/upload

begin E2E-02 "Giden transfer (push/pull), checksum, sabitlenmiş host key"
ORG=$(create_org "OUTB$R" None)
mkdir -p "$DATA_ROOT/storage/outb$R/outbox" "$DATA_ROOT/storage/outb$R/inbox"
head -c $((8 * 1024 * 1024)) /dev/urandom > "$DATA_ROOT/storage/outb$R/outbox/ekstre-$R.dat"
LOCAL_SHA=$(sha256sum "$DATA_ROOT/storage/outb$R/outbox/ekstre-$R.dat" | cut -d' ' -f1)
EP=$(api POST /api/endpoints "{\"organizationId\":\"$ORG\",\"name\":\"partner-ok\",\"host\":\"127.0.0.1\",\"port\":2224,\"username\":\"partner_in\",\"password\":\"$PARTNER_PW\",\"hostKeySha256\":\"$PARTNER_FP\",\"remoteDirectory\":\"/srv/gecit-partner/partner_in/upload\",\"verifyByReadBack\":true}" | json 'd["id"]')
SCAN=$(api POST "/api/endpoints/$EP/scan-hostkey" | json 'd["observed"]')
[[ "$SCAN" == "$PARTNER_FP" ]] && pass "Host key taraması partner sunucusunun parmak izini verdi ($SCAN); pin yönetici tarafından ayrı onaylanır" || fail "scan $SCAN != $PARTNER_FP"
RES=$(api POST "/api/endpoints/$EP/push" "{\"localPath\":\"/outbox/ekstre-$R.dat\"}")
[[ $(echo "$RES" | json 'd["success"]') == True ]] || fail "push failed: $RES"
REMOTE_SHA=$(sha256sum "$PHOME/ekstre-$R.dat" | cut -d' ' -f1)
[[ "$REMOTE_SHA" == "$LOCAL_SHA" && $(echo "$RES" | json 'd["sha256"]') == "$LOCAL_SHA" ]] && pass "Push: partner tarafındaki dosya SHA-256 = kaynak ($LOCAL_SHA), geri okuma doğrulandı" || fail "sha mismatch remote=$REMOTE_SHA"
[[ ! -e "$PHOME/ekstre-$R.dat.gecit-part" ]] && pass "Uzakta geçici .gecit-part kalmadı (atomik yeniden adlandırma)" || fail "part left"
echo "partner'dan gelen $R" > "$PHOME/gelen-$R.txt"; chown partner_in "$PHOME/gelen-$R.txt"
RES2=$(api POST "/api/endpoints/$EP/pull" "{\"remoteName\":\"gelen-$R.txt\",\"localFolder\":\"/inbox\"}")
[[ $(echo "$RES2" | json 'd["success"]') == True && $(sha256sum "$DATA_ROOT/storage/outb$R/inbox/gelen-$R.txt" | cut -d' ' -f1) == $(sha256sum "$PHOME/gelen-$R.txt" | cut -d' ' -f1) ]] &&
  pass "Pull: partner dosyası alındı, hash eşleşti" || fail "pull failed $RES2"
T=$(api GET "/api/transfers?org=$ORG")
[[ $(echo "$T" | json "len([t for t in d if t['channel']=='sftp-client' and t['result']=='Success'])") == 2 ]] && pass "Transfer kayıtları: giden (Outbound) ve gelen (Inbound) sftp-client" || fail "records $T"

begin E2E-05 "Host key uyuşmazlığında bağlantı reddedilir"
EP2=$(api POST /api/endpoints "{\"organizationId\":\"$ORG\",\"name\":\"partner-wrongpin\",\"host\":\"127.0.0.1\",\"port\":2224,\"username\":\"partner_in\",\"password\":\"$PARTNER_PW\",\"hostKeySha256\":\"$LEGACY_FP\",\"remoteDirectory\":\"/srv/gecit-partner/partner_in/upload\"}" | json 'd["id"]')
RES=$(api POST "/api/endpoints/$EP2/push" "{\"localPath\":\"/outbox/ekstre-$R.dat\",\"remoteName\":\"mitm-$R.dat\"}")
[[ $(echo "$RES" | json 'd["result"]') == HostKeyMismatch && ! -e "$PHOME/mitm-$R.dat" ]] && pass "Yanlış pin → HostKeyMismatch, dosya gönderilmedi: $(echo "$RES" | json 'd["error"]' | cut -c1-110)" || fail "$RES"
EP3=$(api POST /api/endpoints "{\"organizationId\":\"$ORG\",\"name\":\"partner-nopin\",\"host\":\"127.0.0.1\",\"port\":2224,\"username\":\"partner_in\",\"password\":\"$PARTNER_PW\",\"remoteDirectory\":\"/srv/gecit-partner/partner_in/upload\"}" | json 'd["id"]')
RES=$(api POST "/api/endpoints/$EP3/push" "{\"localPath\":\"/outbox/ekstre-$R.dat\",\"remoteName\":\"nopin-$R.dat\"}")
[[ $(echo "$RES" | json 'd["result"]') == HostKeyMismatch && ! -e "$PHOME/nopin-$R.dat" ]] && pass "Pin tanımsız → bağlantı kurulmadı (TOFU yok)" || fail "$RES"
[[ $(api GET "/api/audit?type=HostKeyMismatch" | json 'len(d)') -ge 2 ]] && pass "Audit: HostKeyMismatch olayları" || fail "audit"
