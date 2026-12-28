#!/bin/sh
# Checks whether this server can run the NEXUS Gateway and its control panel. It only reads: no installs, no settings, no containers.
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

# Private and shared ranges are left out: devices never reach those anyway.
addr=$(ip -4 -o addr show scope global 2>/dev/null | awk '{sub("/.*","",$4); print $4}' | grep -Ev '^(10\.|127\.|169\.254\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[01])\.|100\.(6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\.)' | sort -u)
if [ "$(echo "$addr" | grep -c .)" -gt 1 ]; then note "this server has several public addresses; put those that NEXUS_ENDPOINT does not use into NEXUS_SERVER_ADDRESSES: $(echo $addr)"; fi

echo "--- for the control panel ---"
free=$(free -m 2>/dev/null | awk '/^Mem/{print $7}')
if [ "${free:-0}" -ge 900 ]; then ok "enough memory for the panel (up to 740 MB) and the gateway (up to 128 MB)"; else note "only ${free:-?} MB of memory available; panel and gateway may use up to 870 MB"; fi
root=$(docker info --format '{{.DockerRootDir}}' 2>/dev/null)
disk=$(df -Pm "${root:-/}" 2>/dev/null | awk 'NR==2{print $4}')
if [ "${disk:-0}" -ge 3000 ]; then ok "$disk MB of disk space free"; else bad "only ${disk:-?} MB of disk space free, 3000 MB are needed"; fi
if docker network inspect dokploy-network >/dev/null 2>&1; then ok "dokploy-network exists"; else bad "there is no dokploy-network; is this the Dokploy server?"; fi
docker compose version >/dev/null 2>&1 && ok "$(docker compose version | head -1)" || bad "Docker Compose is missing"
for n in nexus-panel nexus-gateway; do docker ps -a --format '{{.Label "com.docker.compose.project"}}' 2>/dev/null | grep -qx "$n" && note "a project named $n exists already"; done
note "Whether UDP $PORT is open from outside depends on the provider's firewall panel. This script cannot see that."
