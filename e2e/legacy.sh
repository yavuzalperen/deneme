#!/usr/bin/env bash
# Long-lived OpenSSH sftp sessions against the legacy server, driven through a FIFO (an "already open" session).
trap "" PIPE
# shellcheck disable=SC2034

# legacy_open NAME USER PASSWORD   → starts `sftp -b <fifo>` in the background and waits until it is connected
legacy_open() {
  local n="$1" u="$2" pw="$3"
  rm -f "$OUT/$n.in" "$OUT/$n.out"; mkfifo "$OUT/$n.in"
  ( SSHPASS="$pw" exec sshpass -e sftp "${SSH_OPTS[@]}" -oServerAliveInterval=1 -oServerAliveCountMax=2 -P "$LEGACY_SFTP_PORT" -b "$OUT/$n.in" "$u@127.0.0.1" > "$OUT/$n.out" 2>&1 ) &
  echo $! > "$OUT/$n.pid"
  eval "exec {FD_$n}>\"$OUT/$n.in\""
  legacy_cmd "$n" "pwd"
  wait_until 15 grep -q "Remote working directory" "$OUT/$n.out" || { cat "$OUT/$n.out"; return 1; }
}
legacy_cmd() { # NAME COMMAND
  local fdvar="FD_$1"
  echo "$2" >&"${!fdvar}" 2>/dev/null || return 1
}
legacy_alive() { kill -0 "$(cat "$OUT/$1.pid")" 2>/dev/null; }
legacy_close() {
  local fdvar="FD_$1"
  legacy_cmd "$1" "bye" || true
  eval "exec ${!fdvar}>&-" 2>/dev/null || true
  kill "$(cat "$OUT/$1.pid")" 2>/dev/null || true
}
# legacy_put_via_open_session NAME LOCALFILE REMOTENAME USER → 0 if the file arrived in the legacy home
legacy_put_open() {
  local n="$1" f="$2" r="$3" u="$4"
  legacy_cmd "$n" "put $f upload/$r" || return 1
  wait_until 6 test -f "/srv/gecit-legacy/$u/upload/$r"
}
# legacy_new_connection USER PASSWORD LOCALFILE REMOTENAME → 0 if a brand-new legacy connection could upload
legacy_put_new() {
  printf 'put %s upload/%s\n' "$3" "$4" > "$OUT/legacy-new.b"
  SSHPASS="$2" sshpass -e sftp "${SSH_OPTS[@]}" -P "$LEGACY_SFTP_PORT" -b "$OUT/legacy-new.b" "$1@127.0.0.1" >"$OUT/legacy-new.out" 2>&1 &&
    test -f "/srv/gecit-legacy/$1/upload/$4"
}
