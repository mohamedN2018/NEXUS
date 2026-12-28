#!/usr/bin/env python3
"""NEXUS Gateway: runs WireGuard, NAT, firewall, speed limits and usage counters inside one container.

Commands: serve | add NAME [--down MBIT] [--up MBIT] [--public-key KEY] | limit NAME [--down MBIT] [--up MBIT]
          remove NAME | list | health

It records names of devices, their public keys and byte totals. It never records addresses that a device visits.
"""
import argparse
import base64
import fcntl
import ipaddress
import json
import os
import re
import signal
import sqlite3
import subprocess
import sys
import threading
import time

DATA = os.environ.get("NEXUS_DATA", "/data")
WG, WAN, PORT, MTU = "wg0", os.environ.get("NEXUS_WAN", "eth0"), 51820, 1420
NET4 = ipaddress.ip_network(os.environ.get("NEXUS_SUBNET", "10.86.0.0/24"))
NET6 = ipaddress.ip_network("fd86:6e78::/112")
# Everything that is not the public internet: other containers, the server's own networks, and cloud metadata addresses.
PRIVATE4 = "0.0.0.0/8, 10.0.0.0/8, 100.64.0.0/10, 127.0.0.0/8, 169.254.0.0/16, 172.16.0.0/12, 192.168.0.0/16, 224.0.0.0/3"
NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9 _.-]{0,39}")


def run(*cmd, stdin=None, check=True):
    r = subprocess.run(cmd, input=stdin, capture_output=True, text=True)
    if check and r.returncode:
        raise RuntimeError(f"{' '.join(cmd[:3])} failed: {r.stderr.strip()}")
    return r.stdout


def log(event, **fields):
    print(json.dumps({"at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()), "event": event, **fields}), flush=True)


def valid_key(key):
    try:
        return len(base64.b64decode(key, validate=True)) == 32 and len(key) == 44
    except ValueError:
        return False


def mbit(text):
    v = float(text)
    if not 0.1 <= v <= 10000:
        raise argparse.ArgumentTypeError("must be between 0.1 and 10000 Mbit/s")
    return v


class Store:
    def __init__(self):
        os.makedirs(DATA, mode=0o700, exist_ok=True)
        os.umask(0o077)
        self.db = sqlite3.connect(os.path.join(DATA, "gateway.db"), timeout=10, isolation_level=None)
        self.db.row_factory = sqlite3.Row
        self.db.executescript("""
            pragma journal_mode=wal;
            create table if not exists peer(id integer primary key, name text not null unique collate nocase, public_key text not null unique,
                psk text not null, host integer not null unique, down_mbit real, up_mbit real, created integer not null);
            create table if not exists counter(public_key text primary key, rx integer not null, tx integer not null);
            create table if not exists usage(peer_id integer not null, day text not null, up integer not null, down integer not null, primary key(peer_id, day)) without rowid;
        """)

    def peers(self):
        return self.db.execute("select * from peer order by host").fetchall()

    def find(self, name):
        p = self.db.execute("select * from peer where name=?", (name,)).fetchone()
        if not p:
            raise SystemExit(f"There is no device named {name}.")
        return p

    def add(self, name, public_key, down, up):
        if not NAME.fullmatch(name):
            raise SystemExit("Use 1-40 letters, digits, spaces, dots, dashes or underscores for the name.")
        used = {p["host"] for p in self.peers()}
        host = next((h for h in range(2, NET4.num_addresses - 1) if h not in used), None)
        if host is None:
            raise SystemExit("All addresses of the VPN are in use.")
        psk = run("wg", "genpsk").strip()
        try:
            self.db.execute("insert into peer(name, public_key, psk, host, down_mbit, up_mbit, created) values(?,?,?,?,?,?,?)", (name, public_key, psk, host, down, up, int(time.time())))
        except sqlite3.IntegrityError:
            raise SystemExit("A device with this name or key exists already.") from None
        return self.find(name)

    def count(self, dump):
        """Adds what moved since the last call. WireGuard counts from zero after a restart, so a smaller number starts anew."""
        day = time.strftime("%Y-%m-%d", time.gmtime())
        ids = {p["public_key"]: p["id"] for p in self.peers()}
        self.db.execute("begin immediate")
        try:
            for key, (rx, tx) in dump.items():
                old = self.db.execute("select rx, tx from counter where public_key=?", (key,)).fetchone() or {"rx": 0, "tx": 0}
                up, down = (n - o if n >= o else n for n, o in ((rx, old["rx"]), (tx, old["tx"])))
                self.db.execute("insert or replace into counter values(?,?,?)", (key, rx, tx))
                if key in ids and (up or down):
                    self.db.execute("insert into usage values(?,?,?,?) on conflict do update set up=up+excluded.up, down=down+excluded.down", (ids[key], day, up, down))
            self.db.execute("commit")
        except BaseException:
            self.db.execute("rollback")
            raise


def server_key():
    path = os.path.join(DATA, "server.key")
    if not os.path.exists(path):
        fd = os.open(path + ".new", os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
        with os.fdopen(fd, "w") as f:
            f.write(run("wg", "genkey"))
            f.flush()
            os.fsync(f.fileno())
        os.rename(path + ".new", path)
    with open(path) as f:
        return f.read().strip()


def firewall():
    return f"""
table inet nexus
delete table inet nexus
table inet nexus {{
    chain input {{
        type filter hook input priority 0; policy drop;
        iif lo accept
        ct state established,related accept
        udp dport {PORT} accept
        iifname {WG} meta l4proto icmp accept
    }}
    chain forward {{
        type filter hook forward priority 0; policy drop;
        tcp flags syn tcp option maxseg size set rt mtu
        ct state invalid drop
        oifname {WG} ct state established,related accept
        iifname {WG} oifname {WG} reject comment "devices cannot reach each other"
        iifname {WG} meta nfproto ipv6 reject comment "no IPv6 here; fail fast instead of leaking"
        iifname {WG} ip daddr {{ {PRIVATE4} }} reject comment "no way into the server's networks"
        iifname {WG} oifname {WAN} meta mark set ip saddr & 0.0.255.255 accept
    }}
    chain nat {{
        type nat hook postrouting priority 100; policy accept;
        iifname {WG} oifname {WAN} masquerade
    }}
}}
"""


def shaping(peers, total):
    """Downloads are shaped where they enter the tunnel, uploads where they leave the container (found by their mark)."""
    lines = []
    for dev in (WG, WAN):
        lines += [f"qdisc replace dev {dev} root handle 1: htb default 1", f"class replace dev {dev} parent 1: classid 1:ffff htb rate {total}mbit",
                  f"class replace dev {dev} parent 1:ffff classid 1:1 htb rate 0.1mbit ceil {total}mbit", f"qdisc replace dev {dev} parent 1:1 fq_codel"]
    for p in peers:
        ip, minor = NET4.network_address + p["host"], format(p["host"] + 1, "x")
        for dev, limit in ((WG, p["down_mbit"]), (WAN, p["up_mbit"])):
            ceil = min(limit or total, total)
            lines += [f"class replace dev {dev} parent 1:ffff classid 1:{minor} htb rate {min(ceil, max(total / max(len(peers), 1), 0.1)):.3f}mbit ceil {ceil:.3f}mbit", f"qdisc replace dev {dev} parent 1:{minor} fq_codel"]
        mark = int(ip) & 0xFFFF
        lines += [f"filter add dev {WG} parent 1: protocol ip prio 1 u32 match ip dst {ip}/32 flowid 1:{minor}", f"filter add dev {WAN} parent 1: protocol ip prio 1 handle {mark} fw flowid 1:{minor}"]
    return "\n".join(lines) + "\n"


class Gateway:
    def __init__(self):
        self.store, self.stop, self.wake = Store(), threading.Event(), threading.Event()
        self.total = mbit(os.environ.get("NEXUS_TOTAL_MBIT", "50"))
        self.shape = None

    def up(self):
        run("ip", "link", "del", WG, check=False)
        run("ip", "link", "add", WG, "type", "wireguard")
        run("wg", "set", WG, "listen-port", str(PORT), "private-key", "/dev/stdin", stdin=server_key())
        run("ip", "address", "add", f"{NET4.network_address + 1}/{NET4.prefixlen}", "dev", WG)
        run("ip", "link", "set", WG, "mtu", str(MTU), "up")
        run("nft", "-f", "-", stdin=firewall())
        self.apply()

    def apply(self):
        """Makes the running tunnel match the list of devices without interrupting the ones that stay."""
        peers = self.store.peers()
        conf = f"[Interface]\nPrivateKey = {server_key()}\nListenPort = {PORT}\n" + "".join(
            f"[Peer]\nPublicKey = {p['public_key']}\nPresharedKey = {p['psk']}\nAllowedIPs = {NET4.network_address + p['host']}/32, {NET6.network_address + p['host']}/128\n" for p in peers)
        run("wg", "syncconf", WG, "/dev/stdin", stdin=conf)
        shape = shaping(peers, self.total)
        if shape != self.shape:
            for dev in (WG, WAN):
                run("tc", "qdisc", "del", "dev", dev, "root", check=False)
            run("tc", "-batch", "-", stdin=shape)
            self.shape = shape
        log("applied", devices=len(peers))

    def account(self):
        rows = [r.split("\t") for r in run("wg", "show", WG, "transfer").splitlines()]
        self.store.count({k: (int(rx), int(tx)) for k, rx, tx in rows})

    def serve(self):
        signal.signal(signal.SIGTERM, lambda *_: (self.stop.set(), self.wake.set()))
        signal.signal(signal.SIGINT, lambda *_: (self.stop.set(), self.wake.set()))
        signal.signal(signal.SIGHUP, lambda *_: self.wake.set())
        with open("/run/nexus-gateway.pid", "w") as f:
            f.write(str(os.getpid()))
        self.up()
        log("started", port=PORT, total_mbit=self.total)
        version = self.store.db.execute("pragma data_version").fetchone()[0]
        while not self.stop.is_set():
            woken = self.wake.wait(30)
            self.wake.clear()
            try:
                self.account()
                now = self.store.db.execute("pragma data_version").fetchone()[0]
                if not self.stop.is_set() and (woken or now != version):  # Another process changed the list.
                    version = now
                    self.apply()
            except (RuntimeError, sqlite3.Error) as e:
                log("error", message=str(e))
        run("ip", "link", "del", WG, check=False)
        log("stopped")


def client_config(peer, private_key):
    endpoint = os.environ.get("NEXUS_ENDPOINT", "")
    if not re.fullmatch(r"[A-Za-z0-9.-]+:\d{1,5}|\[[0-9A-Fa-f:]+\]:\d{1,5}", endpoint):
        raise SystemExit("NEXUS_ENDPOINT must be host:port.")
    public = run("wg", "pubkey", stdin=server_key()).strip()
    return (f"[Interface]\nPrivateKey = {private_key}\nAddress = {NET4.network_address + peer['host']}/32, {NET6.network_address + peer['host']}/128\nDNS = {os.environ.get('NEXUS_DNS', '1.1.1.1')}\nMTU = {MTU}\n\n"
            f"[Peer]\nPublicKey = {public}\nPresharedKey = {peer['psk']}\nAllowedIPs = 0.0.0.0/0, ::/0\nEndpoint = {endpoint}\nPersistentKeepalive = 25\n")


def notify():
    try:
        with open("/run/nexus-gateway.pid") as f:
            os.kill(int(f.read()), signal.SIGHUP)
    except (FileNotFoundError, ProcessLookupError, ValueError):
        print("The gateway is not running; the change applies at its next start.", file=sys.stderr)


def health():
    if WG not in run("ip", "-br", "link", "show", "up"):
        raise SystemExit("the tunnel is down")
    if "chain forward" not in run("nft", "list", "table", "inet", "nexus"):
        raise SystemExit("the firewall is missing")


def main():
    p = argparse.ArgumentParser(prog="nexus-gateway")
    s = p.add_subparsers(dest="cmd", required=True)
    for n in ("serve", "list", "health"):
        s.add_parser(n)
    a = s.add_parser("add")
    a.add_argument("name")
    a.add_argument("--public-key", help="made on the device, so that its private key never leaves it")
    li = s.add_parser("limit")
    li.add_argument("name")
    for x in (a, li):
        x.add_argument("--down", type=mbit)
        x.add_argument("--up", type=mbit)
    s.add_parser("remove").add_argument("name")
    o = p.parse_args()

    if o.cmd == "serve":
        lock = open(os.path.join(DATA, "lock"), "w")  # Two agents on one volume would use the same key and addresses.
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            raise SystemExit("Another gateway already uses this data.") from None
        return Gateway().serve()
    if o.cmd == "health":
        return health()
    store = Store()
    if o.cmd == "add":
        if o.public_key and not valid_key(o.public_key):
            raise SystemExit("The public key is not valid.")
        private = None if o.public_key else run("wg", "genkey").strip()
        client_config({"host": 2, "psk": ""}, "")  # Settings are checked before anything is stored.
        peer = store.add(o.name, o.public_key or run("wg", "pubkey", stdin=private).strip(), o.down, o.up)
        notify()
        if private:
            print("# Shown once and not stored. Import it on one device only.", file=sys.stderr)
        print(client_config(peer, private or "PUT-THE-PRIVATE-KEY-OF-THE-DEVICE-HERE"), end="")
    elif o.cmd == "limit":
        store.db.execute("update peer set down_mbit=?, up_mbit=? where id=?", (o.down, o.up, store.find(o.name)["id"]))
        notify()
    elif o.cmd == "remove":
        store.db.execute("delete from peer where id=?", (store.find(o.name)["id"],))
        notify()
    else:
        seen = dict(r.split("\t") for r in run("wg", "show", WG, "latest-handshakes", check=False).splitlines())
        use = {r["peer_id"]: r for r in store.db.execute("select peer_id, sum(up) up, sum(down) down from usage group by peer_id")}
        for q in store.peers():
            u, h = use.get(q["id"]), int(seen.get(q["public_key"], 0))
            print(json.dumps({"name": q["name"], "address": str(NET4.network_address + q["host"]), "down_mbit": q["down_mbit"], "up_mbit": q["up_mbit"], "bytes_down": u["down"] if u else 0, "bytes_up": u["up"] if u else 0, "last_seen_seconds": int(time.time()) - h if h else None}))


if __name__ == "__main__":
    main()
