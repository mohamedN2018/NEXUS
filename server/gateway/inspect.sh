#!/bin/sh
# Checks whether this server can run the NEXUS Gateway. It only reads: no installs, no settings, no containers.
# Usage: sh inspect.sh [udp port]
PORT=${1:-51820}
ok() { echo "OK    $*"; }; bad() { echo "STOP  $*"; }; note() { echo "NOTE  $*"; }

echo "Kernel $(uname -r), $(. /etc/os-release 2>/dev/null; echo "${PRETTY_NAME:-unknown system}"), $(nproc) CPU"
free -m 2>/dev/null | awk '/^Mem/{print "Memory: "$7" MB available of "$2" MB"}'

if [ -d /sys/module/wireguard ] || grep -qw wireguard "/lib/modules/$(uname -r)/modules.builtin" 2>/dev/null; then ok "WireGuard is loaded or built in"
elif find "/lib/modules/$(uname -r)" -name 'wireguard.ko*' 2>/dev/null | grep -q .; then note "WireGuard exists but is not loaded. The first start needs 'modprobe wireguard' as root"
else bad "This kernel has no WireGuard module (common on OpenVZ and LXC servers)"; fi
for m in sch_htb sch_fq_codel cls_u32 cls_fw nf_tables; do
  if [ -d "/sys/module/$m" ] || grep -q "/$m.ko" "/lib/modules/$(uname -r)/modules.builtin" 2>/dev/null || find "/lib/modules/$(uname -r)" -name "$m.ko*" 2>/dev/null | grep -q .; then ok "$m"; else bad "missing kernel module $m"; fi
done

if ! docker info >/dev/null 2>&1; then bad "Docker is not usable from this account"; else
  ok "Docker $(docker version --format '{{.Server.Version}}')"
  docker network ls -q | xargs docker network inspect --format '{{.Name}} {{range .IPAM.Config}}{{.Subnet}} {{end}}' 2>/dev/null | grep ' 10\.86\.' && bad "a Docker network already uses 10.86.0.0/24; set NEXUS_SUBNET" || ok "10.86.0.0/24 is free in Docker"
  docker ps --format '{{.Names}} {{.Ports}}' | grep "$PORT->.*/udp" && bad "a container already uses UDP $PORT"
fi
if ss -Hlun "sport = :$PORT" 2>/dev/null | grep -q .; then bad "UDP $PORT is in use"; else ok "UDP $PORT is free"; fi
note "Whether UDP $PORT is open from outside depends on the provider's firewall panel. This script cannot see that."
