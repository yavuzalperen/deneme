#!/usr/bin/env bash
# Shared helpers for Geçit MFT end-to-end tests. Uses only curl, jq-less python3, OpenSSH sftp/ssh, sshpass and expect.
set -euo pipefail

E2E_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$E2E_DIR/.." && pwd)"
OUT="${E2E_OUT:-$E2E_DIR/out}"
mkdir -p "$OUT"
GECIT_HTTP="${GECIT_HTTP:-http://127.0.0.1:8080}"
GECIT_SFTP_PORT="${GECIT_SFTP_PORT:-2222}"
LEGACY_SFTP_PORT="${LEGACY_SFTP_PORT:-2223}"
CLOSER_HTTP="${CLOSER_HTTP:-http://127.0.0.1:5080}"
SANDBOX_HTTP="${SANDBOX_HTTP:-http://127.0.0.1:5090}"
DATA_ROOT="${GECIT_DATA_ROOT:-$ROOT/data/gecit}"
ADMIN_JAR="$OUT/admin.cookies"
APPROVER_JAR="$OUT/approver.cookies"
RUN_ID="${RUN_ID:-$(date +%s)}"

SSH_OPTS=(-oBatchMode=no -oStrictHostKeyChecking=no -oUserKnownHostsFile=/dev/null -oLogLevel=ERROR -oConnectTimeout=10)

log()  { printf '\033[1;34m[%s]\033[0m %s\n' "$(date +%H:%M:%S)" "$*"; }
pass() { printf '\033[1;32m  PASS\033[0m %s\n' "$*"; echo "PASS $CURRENT_TEST: $*" >> "$OUT/results.txt"; }
fail() { printf '\033[1;31m  FAIL\033[0m %s\n' "$*"; echo "FAIL $CURRENT_TEST: $*" >> "$OUT/results.txt"; exit 1; }
begin() { CURRENT_TEST="$1"; log "=== $1: $2"; }

# json <expr> : evaluates a python expression on stdin JSON bound to `d`
json() { python3 -c "import sys,json; d=json.load(sys.stdin); v=($1); print(v if not isinstance(v,(dict,list)) else json.dumps(v))"; }

admin_login() {
  curl -sf -c "$ADMIN_JAR" -H 'Content-Type: application/json' -H 'X-Gecit-Csrf: 1' \
    -d "{\"username\":\"admin\",\"password\":\"${GECIT_ADMIN_PASSWORD:-Demo-Admin-2026!}\"}" "$GECIT_HTTP/api/auth/login" >/dev/null
  curl -sf -c "$APPROVER_JAR" -H 'Content-Type: application/json' -H 'X-Gecit-Csrf: 1' \
    -d "{\"username\":\"approver\",\"password\":\"${GECIT_APPROVER_PASSWORD:-Demo-Approver-2026!}\"}" "$GECIT_HTTP/api/auth/login" >/dev/null
}
# api METHOD PATH [JSON]
api() {
  local m="$1" p="$2" body="${3:-}"
  if [[ -n "$body" ]]; then
    curl -sS -b "$ADMIN_JAR" -X "$m" -H 'Content-Type: application/json' -H 'X-Gecit-Csrf: 1' -d "$body" "$GECIT_HTTP$p"
  else
    curl -sS -b "$ADMIN_JAR" -X "$m" -H 'X-Gecit-Csrf: 1' "$GECIT_HTTP$p"
  fi
}
approver_api() {
  curl -sS -b "$APPROVER_JAR" -X "$1" -H 'Content-Type: application/json' -H 'X-Gecit-Csrf: 1' -d "${3:-{\}}" "$GECIT_HTTP$2"
}

# create_org CODE CUTOVERMODE -> prints org id
create_org() {
  api POST /api/organizations "{\"code\":\"$1\",\"name\":\"$1 A.S.\",\"rootFolder\":\"$(echo "$1" | tr 'A-Z' 'a-z')\",\"cutoverMode\":\"$2\"}" | json 'd["id"]'
}
# create_user ORGID USERNAME KIND -> prints user id
create_user() {
  api POST /api/users "{\"organizationId\":\"$1\",\"username\":\"$2\",\"kind\":\"$3\",\"email\":\"$2@partner.example\",\"phone\":\"+900000000000\"}" | json 'd["id"]'
}
set_perm() { # ORGID USERID|null PATH PERMS(json array)
  local uid="$2"; [[ "$uid" == "null" ]] && uid=null || uid="\"$uid\""
  api POST /api/permissions "{\"organizationId\":\"$1\",\"userId\":$uid,\"path\":\"$3\",\"perms\":$4}" >/dev/null
}
map_legacy() { api POST "/api/users/$1/legacy-identities" "{\"legacyUsername\":\"$2\"}" >/dev/null; }

# Issues a temporary password and reads it from the dev outbox (never from logs).
temp_password() { # USERID USERNAME
  api POST "/api/users/$1/temporary-password" '{"channel":"email"}' >/dev/null
  local f; f=$(ls -t "$DATA_ROOT/outbox/$2@"* | head -1)
  grep '^Geçici parola:' "$f" | sed 's/^Geçici parola: //'
}

# Activate a human user through SFTP keyboard-interactive (temporary password + new password), using OpenSSH sftp.
sftp_activate() { # USERNAME TEMP NEWPW  → exit 0 on success, 3 if the server rejected the change (message printed)
  expect -c "
    set timeout 40
    spawn sftp -P $GECIT_SFTP_PORT -oStrictHostKeyChecking=no -oUserKnownHostsFile=/dev/null -oLogLevel=ERROR -oPreferredAuthentications=keyboard-interactive $1@127.0.0.1
    expect \"Gecici veya mevcut parola:\" { send -- \"$2\r\" } timeout { exit 4 }
    expect \"Yeni parola:\" { send -- \"$3\r\" } timeout { exit 4 }
    expect \"Yeni parola (tekrar):\" { send -- \"$3\r\" } timeout { exit 4 }
    expect {
      \"sftp>\" { send \"bye\r\"; expect eof; exit 0 }
      \"mevcut parola:\" { close; exit 3 }
      \"Permission denied\" { exit 3 }
      timeout { close; exit 4 }
      eof { exit 5 }
    }
  "
}

# sftp_batch PORT USER PASSWORD BATCHFILE  (password auth; OpenSSH sftp in batch mode)
sftp_batch() {
  SSHPASS="$3" sshpass -e sftp "${SSH_OPTS[@]}" -oPreferredAuthentications=password,keyboard-interactive -P "$1" -b "$4" "$2@127.0.0.1"
}
# sftp_key PORT USER KEYFILE BATCHFILE
sftp_key() {
  sftp "${SSH_OPTS[@]}" -oBatchMode=yes -oPreferredAuthentications=publickey -oIdentitiesOnly=yes -i "$3" -P "$1" -b "$4" "$2@127.0.0.1"
}

wait_until() { # TIMEOUT_SECONDS CMD...
  local t="$1"; shift
  local end=$((SECONDS + t))
  until "$@"; do (( SECONDS >= end )) && return 1; sleep 0.5; done
}

closer_control() { curl -sf -X POST -H 'Content-Type: application/json' -d "$1" "$CLOSER_HTTP/_control" >/dev/null; }
sandbox_control() { curl -sf -X POST -H 'Content-Type: application/json' -d "$1" "$SANDBOX_HTTP/_control" >/dev/null; }
cutover_state_for() { # USERNAME -> state of the cutover triggered by that user (or empty)
  api GET /api/cutovers | json "next((c['state'] for c in d if c['triggerUsername']=='$1'), '')"
}
