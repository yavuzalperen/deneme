#!/usr/bin/env bash
# Geçit MFT — single-command local environment.
#   ./run.sh up      build + start SQL Server, legacy SFTP (OpenSSH :2223), partner SFTP (OpenSSH :2224),
#                    legacy closer (:5080), test sandbox (:5090), Geçit (API :8080, SFTP :2222),
#                    web UI — Next.js + Ant Design (:3000)
#   ./run.sh test    run the end-to-end suite (OpenSSH sftp client) + unit tests
#   ./run.sh demo    run the end-to-end suite only
#   ./run.sh down    stop everything started by `up`
#   ./run.sh status  show component health
# Requirements: Linux, root (the legacy/partner OpenSSH servers use OS accounts), .NET 10 SDK, openssh-server/client,
# sshpass, expect, python3, and SQL Server reachable (local install, GECIT_SQL connection string, or docker).
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
D="$ROOT/data"
PIDS="$D/pids"
mkdir -p "$D" "$PIDS" "$D/logs"

ensure_secrets() {
  local f="$D/.env.local"
  if [[ ! -f "$f" ]]; then
    touch "$f"; chmod 600 "$f"
    cat > "$f" <<EOF
GECIT_SA_PASSWORD='Gecit_$(head -c 12 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 12)_9a!'
GECIT_CLOSER_TOKEN='$(head -c 24 /dev/urandom | base64 | tr -dc 'A-Za-z0-9')'
GECIT_CLOSER_HMAC='$(head -c 32 /dev/urandom | base64 | tr -dc 'A-Za-z0-9')'
GECIT_SANDBOX_TOKEN='$(head -c 24 /dev/urandom | base64 | tr -dc 'A-Za-z0-9')'
EOF
  fi
  # shellcheck disable=SC1090
  source "$f"
  if [[ -f /var/opt/mssql/.gecit-sa ]]; then GECIT_SA_PASSWORD="$(cat /var/opt/mssql/.gecit-sa)"; fi
  export GECIT_SA_PASSWORD GECIT_CLOSER_TOKEN GECIT_CLOSER_HMAC GECIT_SANDBOX_TOKEN
}

port_open() { (exec 3<>"/dev/tcp/127.0.0.1/$1") 2>/dev/null; }
wait_port() { local p="$1" n="${2:-60}"; for _ in $(seq "$n"); do port_open "$p" && return 0; sleep 1; done; echo "port $p did not open" >&2; return 1; }
wait_http() { local u="$1" n="${2:-90}"; for _ in $(seq "$n"); do curl -sf "$u" >/dev/null && return 0; sleep 1; done; echo "$u not healthy" >&2; return 1; }

start_sql() {
  if [[ -n "${GECIT_SQL:-}" ]]; then CONN="$GECIT_SQL"; return; fi
  CONN="Server=127.0.0.1,1433;Database=Gecit;User Id=sa;Password=$GECIT_SA_PASSWORD;TrustServerCertificate=True;Encrypt=False"
  if port_open 1433; then echo "SQL Server already listening on :1433"; return; fi
  if [[ -x /opt/mssql/bin/sqlservr ]]; then
    echo "starting local SQL Server (Developer edition)"
    if [[ ! -f /var/opt/mssql/.gecit-sa ]]; then
      ACCEPT_EULA=Y MSSQL_PID=Developer MSSQL_SA_PASSWORD="$GECIT_SA_PASSWORD" /opt/mssql/bin/mssql-conf -n setup accept-eula >/dev/null 2>&1 || true
      echo "$GECIT_SA_PASSWORD" > /var/opt/mssql/.gecit-sa; chmod 600 /var/opt/mssql/.gecit-sa
    fi
    nohup su mssql -s /bin/bash -c /opt/mssql/bin/sqlservr > "$D/logs/sqlservr.log" 2>&1 &
    echo $! > "$PIDS/sqlservr.pid"
  elif command -v docker >/dev/null && docker info >/dev/null 2>&1; then
    echo "starting SQL Server container"
    docker run -d --name gecit-mssql -e ACCEPT_EULA=Y -e MSSQL_PID=Developer -e MSSQL_SA_PASSWORD="$GECIT_SA_PASSWORD" -p 1433:1433 mcr.microsoft.com/mssql/server:2025-latest >/dev/null
  else
    echo "No SQL Server: install mssql-server, start docker, or set GECIT_SQL" >&2; exit 1
  fi
  wait_port 1433 120
  sleep 3
}

write_sshd_config() { # NAME PORT
  local n="$1" p="$2" dir="$D/$1"
  mkdir -p "$dir"
  [[ -f "$dir/ssh_host_ecdsa_key" ]] || ssh-keygen -q -t ecdsa -b 384 -N '' -f "$dir/ssh_host_ecdsa_key"
  cat > "$dir/sshd_config" <<EOF
Port $p
ListenAddress 127.0.0.1
HostKey $dir/ssh_host_ecdsa_key
PidFile $dir/sshd.pid
PasswordAuthentication yes
KbdInteractiveAuthentication no
PubkeyAuthentication yes
UsePAM no
PermitRootLogin no
DenyGroups gecit-closed
AllowGroups gecit-$n
Subsystem sftp internal-sftp
ForceCommand internal-sftp
AllowTcpForwarding no
X11Forwarding no
LogLevel VERBOSE
EOF
}

start_openssh() {
  if [[ $EUID -ne 0 ]]; then echo "the legacy/partner OpenSSH servers need root (OS accounts); run as root or use docker compose" >&2; exit 1; fi
  mkdir -p /run/sshd /srv/gecit-legacy /srv/gecit-partner
  chmod 755 /srv/gecit-legacy /srv/gecit-partner
  getent group gecit-closed >/dev/null || groupadd gecit-closed
  getent group gecit-legacy >/dev/null || groupadd gecit-legacy
  getent group gecit-partner >/dev/null || groupadd gecit-partner
  write_sshd_config legacy 2223
  write_sshd_config partner 2224
  for n in legacy partner; do
    if [[ -f "$D/$n/sshd.pid" ]] && kill -0 "$(cat "$D/$n/sshd.pid")" 2>/dev/null; then continue; fi
    /usr/sbin/sshd -f "$D/$n/sshd_config" -E "$D/logs/sshd-$n.log"
  done
  # partner inbound account used by the outbound (bank → partner) tests
  "$ROOT/e2e/os-user.sh" add partner partner_in 'Partner-In-2026!' >/dev/null
}

start_dotnet() { # NAME DLL ENV...
  local name="$1" dll="$2"; shift 2
  if [[ -f "$PIDS/$name.pid" ]] && kill -0 "$(cat "$PIDS/$name.pid")" 2>/dev/null; then echo "$name already running"; return; fi
  ( cd "$ROOT"; env "$@" nohup dotnet "$dll" > "$D/logs/$name.log" 2>&1 & echo $! > "$PIDS/$name.pid" )
}

start_web() {
  if ! command -v node >/dev/null; then echo "node not found: web UI (web/) skipped" >&2; return; fi
  if [[ -f "$PIDS/web.pid" ]] && kill -0 "$(cat "$PIDS/web.pid")" 2>/dev/null; then echo "web already running"; return; fi
  echo "building web UI (Next.js)"
  ( cd "$ROOT/web"
    [[ -d node_modules ]] || npm ci --no-audit --no-fund > "$D/logs/web-install.log" 2>&1
    NEXT_TELEMETRY_DISABLED=1 npx next build > "$D/logs/web-build.log" 2>&1 ) || { tail -30 "$D/logs/web-build.log"; exit 1; }
  ( cd "$ROOT/web"; GECIT_API_URL=http://127.0.0.1:8080 NEXT_TELEMETRY_DISABLED=1 nohup npx next start -p 3000 -H 127.0.0.1 > "$D/logs/web.log" 2>&1 & echo $! > "$PIDS/web.pid" )
  wait_http http://127.0.0.1:3000/login 90
}

cmd_up() {
  ensure_secrets
  start_sql
  echo "building (.NET 10)"
  dotnet build "$ROOT/Gecit.slnx" -c Release -v q -nologo > "$D/logs/build.log" 2>&1 || { tail -30 "$D/logs/build.log"; exit 1; }
  start_openssh
  local bin=bin/Release/net10.0
  start_dotnet closer "$ROOT/tools/Gecit.LegacyCloser/$bin/Gecit.LegacyCloser.dll" ASPNETCORE_URLS=http://127.0.0.1:5080 \
    Closer__BearerToken="$GECIT_CLOSER_TOKEN" Closer__HmacSecret="$GECIT_CLOSER_HMAC" Closer__StateFile="$D/legacy/closures.json"
  start_dotnet sandbox "$ROOT/tools/Gecit.FakeSandbox/$bin/Gecit.FakeSandbox.dll" ASPNETCORE_URLS=http://127.0.0.1:5090 Sandbox__BearerToken="$GECIT_SANDBOX_TOKEN"
  start_dotnet gecit "$ROOT/src/Gecit.Server/$bin/Gecit.Server.dll" ASPNETCORE_ENVIRONMENT=Development \
    ASPNETCORE_CONTENTROOT="$ROOT/src/Gecit.Server" \
    ConnectionStrings__Gecit="$CONN" Gecit__DataRoot="$D/gecit" Gecit__Syslog__JsonFile="$D/gecit/logs/audit.jsonl" \
    Gecit__LegacyCloser__BearerToken="$GECIT_CLOSER_TOKEN" Gecit__LegacyCloser__HmacSecret="$GECIT_CLOSER_HMAC" \
    Gecit__Sandbox__BearerToken="$GECIT_SANDBOX_TOKEN" ${GECIT_EXTRA_ENV:-}
  wait_http http://127.0.0.1:5080/health 60
  wait_http http://127.0.0.1:5090/health 60
  wait_http http://127.0.0.1:8080/health 120
  start_web
  cmd_status
  cat <<EOF

Geçit MFT is up.
  Admin UI   : http://127.0.0.1:3000/          (admin / Demo-Admin-2026!, approver / Demo-Approver-2026!  — demo values, Development only)
  Portal     : http://127.0.0.1:3000/portal/
  API        : http://127.0.0.1:8080/api/
  SFTP (new) : sftp -P 2222 <user>@127.0.0.1        host key $(curl -s http://127.0.0.1:8080/health | python3 -c 'import sys,json;print(json.load(sys.stdin)["hostKey"])')
  SFTP legacy: sftp -P 2223 <legacy_user>@127.0.0.1  (OpenSSH)
  SFTP partner: sftp -P 2224 partner_in@127.0.0.1    (OpenSSH)
  Logs       : $D/logs/
EOF
}

cmd_down() {
  [[ -f "$PIDS/web.pid" ]] && { pkill -P "$(cat "$PIDS/web.pid")" 2>/dev/null; kill "$(cat "$PIDS/web.pid")" 2>/dev/null; } || true
  pkill -f "next-server" 2>/dev/null || true; rm -f "$PIDS/web.pid"
  for n in gecit closer sandbox; do
    [[ -f "$PIDS/$n.pid" ]] && kill "$(cat "$PIDS/$n.pid")" 2>/dev/null || true
    rm -f "$PIDS/$n.pid"
  done
  for n in legacy partner; do [[ -f "$D/$n/sshd.pid" ]] && kill "$(cat "$D/$n/sshd.pid")" 2>/dev/null || true; done
  if [[ -f "$PIDS/sqlservr.pid" ]]; then pkill -f /opt/mssql/bin/sqlservr || true; rm -f "$PIDS/sqlservr.pid"; fi
  docker rm -f gecit-mssql >/dev/null 2>&1 || true
  echo "stopped"
}

cmd_status() {
  for c in "gecit http://127.0.0.1:8080/health" "web http://127.0.0.1:3000/login" "closer http://127.0.0.1:5080/health" "sandbox http://127.0.0.1:5090/health"; do
    set -- $c; printf '%-8s %s\n' "$1" "$(curl -sf "$2" >/dev/null && echo up || echo DOWN)"
  done
  for p in "sftp-new 2222" "legacy 2223" "partner 2224" "mssql 1433"; do
    set -- $p; printf '%-8s %s\n' "$1" "$(port_open "$2" && echo up || echo DOWN)"
  done
}

case "${1:-up}" in
  up) cmd_up ;;
  down) cmd_down ;;
  status) cmd_status ;;
  demo) ensure_secrets; "$ROOT/e2e/run-all.sh" ;;
  restart-gecit)  # used by restart / crash-recovery tests; GECIT_EXTRA_ENV="Gecit__Testing__CrashAfterDeliveryWrite=Copy" etc.
    ensure_secrets; start_sql
    [[ -f "$PIDS/gecit.pid" ]] && kill -9 "$(cat "$PIDS/gecit.pid")" 2>/dev/null || true; rm -f "$PIDS/gecit.pid"; sleep 1
    start_dotnet gecit "$ROOT/src/Gecit.Server/bin/Release/net10.0/Gecit.Server.dll" ASPNETCORE_ENVIRONMENT=Development \
      ASPNETCORE_CONTENTROOT="$ROOT/src/Gecit.Server" \
      ConnectionStrings__Gecit="$CONN" Gecit__DataRoot="$D/gecit" Gecit__Syslog__JsonFile="$D/gecit/logs/audit.jsonl" \
      Gecit__LegacyCloser__BearerToken="$GECIT_CLOSER_TOKEN" Gecit__LegacyCloser__HmacSecret="$GECIT_CLOSER_HMAC" \
      Gecit__Sandbox__BearerToken="$GECIT_SANDBOX_TOKEN" ${GECIT_EXTRA_ENV:-}
    wait_http http://127.0.0.1:8080/health 120 ;;
  test) ensure_secrets; "$ROOT/e2e/run-all.sh" && node "$ROOT/e2e/ui/ui-test.cjs" && GECIT_TEST_SQL="${GECIT_SQL:-Server=127.0.0.1,1433;Database=GecitUnitTests;User Id=sa;Password=$GECIT_SA_PASSWORD;TrustServerCertificate=True;Encrypt=False}" dotnet test "$ROOT/tests/Gecit.Tests" -c Release ;;
  ui-test) ensure_secrets; node "$ROOT/e2e/ui/ui-test.cjs" ;;
  *) echo "usage: $0 up|down|status|test|demo|ui-test|restart-gecit"; exit 2 ;;
esac
