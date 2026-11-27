#!/usr/bin/env bash
# Must run last: every password / temporary password used by the suite is searched for in product logs and the audit trail.
source "$(dirname "$0")/../lib.sh"
admin_login
begin E2E-19 "Loglarda ve audit kayıtlarında parola bulunmaz"
api GET "/api/audit?take=5000" > "$OUT/audit-dump.json"
FILES=("$ROOT"/data/logs/*.log "$DATA_ROOT/logs/audit.jsonl" "$OUT/audit-dump.json")
N=$(sort -u "$OUT/secrets.txt" | grep -c . || true)
[[ "$N" -gt 0 ]] || fail "no secrets recorded"
hits=0
while IFS= read -r s; do
  [[ -z "$s" ]] && continue
  if grep -rFq -- "$s" "${FILES[@]}" 2>/dev/null; then echo "  leaked: ${s:0:3}*** in $(grep -rFl -- "$s" "${FILES[@]}" | tr '\n' ' ')"; hits=$((hits+1)); fi
done < <(sort -u "$OUT/secrets.txt")
[[ $hits -eq 0 ]] && pass "$N farklı parola/geçici parola, ${#FILES[@]} log/audit dosyasında arandı: hiçbiri bulunmadı" || fail "$hits secrets found in logs"
grep -q '"foType":3' "$DATA_ROOT/logs/audit.jsonl" && grep -q '"foType":1' "$DATA_ROOT/logs/audit.jsonl" && pass "SIEM JSON akışında FileOrbis uyumlu foType (3=upload, 1=download) mevcut" || fail "foType"
grep -q '"type":"CutoverTriggered"' "$DATA_ROOT/logs/audit.jsonl" && grep -q '"type":"LoginSuccess"' "$DATA_ROOT/logs/audit.jsonl" && pass "Giriş ve geçiş olayları SIEM akışında (dosya olayına gerek yok)" || fail "login events"
