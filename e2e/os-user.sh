#!/usr/bin/env bash
# Manage OS accounts of the OpenSSH-based legacy / partner SFTP servers (test fixture, requires root).
#   os-user.sh add <legacy|partner> <user> <password> [pubkey-file]
#   os-user.sh del <user>
set -euo pipefail
cmd="$1"
case "$cmd" in
  add)
    sys="$2" user="$3" pw="$4" key="${5:-}"
    home="/srv/gecit-$sys/$user"
    if ! id -u "$user" >/dev/null 2>&1; then
      useradd -M -d "$home" -s /usr/sbin/nologin -g "gecit-$sys" "$user"
    fi
    gpasswd -d "$user" gecit-closed >/dev/null 2>&1 || true
    echo "$user:$pw" | chpasswd
    usermod -U "$user" >/dev/null 2>&1 || true
    mkdir -p "$home/upload" "$home/.ssh"
    if [[ -n "$key" ]]; then cp "$key" "$home/.ssh/authorized_keys"; fi
    chown -R "$user:gecit-$sys" "$home"; chmod 700 "$home/.ssh"; chmod 755 "$home"
    [[ -f "$home/.ssh/authorized_keys" ]] && chmod 600 "$home/.ssh/authorized_keys"
    echo "$user"
    ;;
  del)
    pkill -KILL -u "$2" 2>/dev/null || true
    userdel "$2" 2>/dev/null || true
    ;;
esac
