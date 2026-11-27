#!/usr/bin/env bash
set -euo pipefail
mkdir -p /run/sshd /srv/gecit-legacy /srv/gecit-partner /data
for g in gecit-closed gecit-legacy gecit-partner; do getent group $g >/dev/null || groupadd $g; done
for n in legacy:2223 partner:2224; do
  name=${n%%:*} port=${n##*:} dir=/data/$name; mkdir -p $dir
  [[ -f $dir/ssh_host_ecdsa_key ]] || ssh-keygen -q -t ecdsa -b 384 -N '' -f $dir/ssh_host_ecdsa_key
  cat > $dir/sshd_config <<CFG
Port $port
HostKey $dir/ssh_host_ecdsa_key
PidFile $dir/sshd.pid
PasswordAuthentication yes
KbdInteractiveAuthentication no
UsePAM no
PermitRootLogin no
DenyGroups gecit-closed
AllowGroups gecit-$name
Subsystem sftp internal-sftp
ForceCommand internal-sftp
AllowTcpForwarding no
CFG
  /usr/sbin/sshd -f $dir/sshd_config
done
os-user.sh add partner partner_in "${PARTNER_PASSWORD:-Partner-In-2026!}" >/dev/null
# demo legacy accounts: LEGACY_USERS="acme_a:Pass1 acme_b:Pass2"
for up in ${LEGACY_USERS:-}; do os-user.sh add legacy "${up%%:*}" "${up#*:}" >/dev/null; done
exec dotnet /app/Gecit.LegacyCloser.dll
