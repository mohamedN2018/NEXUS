#!/usr/bin/env python3
"""NEXUS Gateway: runs WireGuard, NAT, firewall, speed limits and usage counters inside one container.

Commands: serve | add NAME [--down MBIT] [--up MBIT] [--public-key KEY] | limit NAME [--down MBIT] [--up MBIT]
          remove NAME | list | health

With NEXUS_PANEL_URL and NEXUS_PANEL_TOKEN the list of devices comes from the NEXUS control panel. Forwarding never waits
for the panel: while it cannot be reached, the last known devices, speeds and allowances stay in force, and usage is kept
here until it has been counted there exactly once.

It records names of devices, their public keys and byte totals. It never records addresses that a device visits.
"""
import argparse
import base64
import datetime
import fcntl
import http.client
import ipaddress
import json
import os
import re
import secrets
import signal
import socket
import sqlite3
import ssl
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
import uuid

VERSION = "1.2.0"
MOST = 1 << 60  # Bytes. Larger numbers are mistakes, and SQLite could not store them.
PANEL = os.environ.get("NEXUS_PANEL_URL", "").rstrip("/")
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
            create table if not exists meta(key text primary key, value text not null) without rowid;
            create table if not exists allowance(id text primary key, left integer not null, total integer not null, slow_mbit real, until text not null, period text not null, reset_day integer not null) without rowid;
            create table if not exists pending(panel_id text not null, day text not null, up integer not null, down integer not null, primary key(panel_id, day)) without rowid;
            create table if not exists report(seq integer primary key, body text not null);
            create table if not exists usage(peer_id integer not null, day text not null, up integer not null, down integer not null, primary key(peer_id, day)) without rowid;
        """)
        known = {r["name"] for r in self.db.execute("pragma table_info(peer)")}
        for column in ("panel_id", "account"):
            if column not in known:
                self.db.execute(f"alter table peer add column {column} text")

    def meta(self, key, make=None):
        r = self.db.execute("select value from meta where key=?", (key,)).fetchone()
        if r is None and make is not None:
            self.put(key, make)
            return str(make)
        return r["value"] if r else None

    def put(self, key, value):
        self.db.execute("insert or replace into meta values(?,?)", (key, str(value)))

    def change(self):
        """A transaction: with store.change(): ..."""
        return Change(self.db)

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
        with self.change():
            peers = {p["public_key"]: p for p in self.peers()}
            # A new period begins with the full allowance, also when the panel is away.
            for a in self.db.execute("select * from allowance where until<=?", (day,)).fetchall():
                self.db.execute("update allowance set left=total, until=? where id=?", (next_reset(a["period"], a["reset_day"], day), a["id"]))
            for key, (rx, tx) in dump.items():
                old = self.db.execute("select rx, tx from counter where public_key=?", (key,)).fetchone() or {"rx": 0, "tx": 0}
                up, down = (n - o if n >= o else n for n, o in ((rx, old["rx"]), (tx, old["tx"])))
                self.db.execute("insert or replace into counter values(?,?,?)", (key, rx, tx))
                if key in peers and (up or down):
                    p = peers[key]
                    self.db.execute("insert into usage values(?,?,?,?) on conflict do update set up=up+excluded.up, down=down+excluded.down", (p["id"], day, up, down))
                    if p["panel_id"]:
                        self.db.execute("insert into pending values(?,?,?,?) on conflict do update set up=up+excluded.up, down=down+excluded.down", (p["panel_id"], day, up, down))
                        self.db.execute("update allowance set left=max(0, left-?) where id=?", (up + down, p["account"]))
            # A key that comes back later is counted from zero by WireGuard.
            self.db.executemany("delete from counter where public_key=?", [(r["public_key"],) for r in self.db.execute("select public_key from counter").fetchall() if r["public_key"] not in dump])

    # ---- Exchange with the panel ----

    def report(self):
        """The one report that waits for its confirmation. It never changes, so the panel can recognise a repetition."""
        r = self.db.execute("select seq, body from report order by seq limit 1").fetchone()
        if r is None:
            with self.change():
                rows = self.db.execute("select * from pending limit 2000").fetchall()
                if not rows:
                    return None
                seq = int(self.meta("seq", 0)) + 1
                body = json.dumps([{"id": x["panel_id"], "day": x["day"], "down": x["down"], "up": x["up"]} for x in rows])
                self.db.execute("insert into report values(?,?)", (seq, body))
                self.db.executemany("delete from pending where panel_id=? and day=?", [(x["panel_id"], x["day"]) for x in rows])
                self.put("seq", seq)
            return seq, body
        return r["seq"], r["body"]

    def confirmed(self, seq):
        with self.change():
            self.db.execute("delete from report where seq<=?", (seq,))
            if seq > int(self.meta("seq", 0)):  # An older copy of this store was restored. Its next numbers are used up already.
                self.put("epoch", secrets.token_hex(16))
                self.put("seq", 0)

    def follow(self, orders):
        """Replaces devices and allowances. Returns False when nothing that concerns the tunnel has changed."""
        with self.change():
            def state():
                return [tuple(r) for r in self.db.execute("select panel_id, public_key, host, down_mbit, up_mbit, account from peer order by panel_id")]
            before = state()
            for p in self.peers():
                if p["panel_id"] not in orders["devices"]:
                    self.db.execute("delete from usage where peer_id=?", (p["id"],))
                    self.db.execute("delete from peer where id=?", (p["id"],))
            # Addresses and keys may be exchanged between devices, so they are cleared before new ones are set.
            self.db.execute("update peer set host=-id, public_key='-' || id")
            for i, d in orders["devices"].items():
                self.db.execute("insert into peer(name, panel_id, public_key, psk, host, down_mbit, up_mbit, account, created) values(?,?,?,'',?,?,?,?,?) on conflict(name) do update set public_key=excluded.public_key, host=excluded.host, down_mbit=excluded.down_mbit, up_mbit=excluded.up_mbit, account=excluded.account",
                                (i, i, d["key"], d["host"], d["down_mbit"], d["up_mbit"], d["group"], int(time.time())))
            # What the panel does not know yet is already gone from the allowance, if it belongs to the present period.
            unsent = {}
            waiting = [(r["panel_id"], r["day"], r["up"] + r["down"]) for r in self.db.execute("select * from pending")]
            for r in self.db.execute("select body from report"):
                waiting += [(x["id"], x["day"], x["up"] + x["down"]) for x in json.loads(r["body"])]
            for i, day, n in waiting:
                group = orders["devices"].get(i, {}).get("group")
                if group in orders["groups"] and day >= orders["groups"][group]["start"]:
                    unsent[group] = unsent.get(group, 0) + n
            self.db.execute("delete from allowance")
            for i, g in orders["groups"].items():
                self.db.execute("insert into allowance values(?,?,?,?,?,?,?)", (i, max(0, g["left"] - unsent.get(i, 0)), g["limit"], g["slow_mbit"], g["until"], g["period"], g["reset_day"]))
            return state() != before

    def used_up(self):
        """Accounts without data, with the speed that is left to them (None: blocked)."""
        return {r["id"]: r["slow_mbit"] for r in self.db.execute("select id, slow_mbit from allowance where left=0")}


class Change:
    def __init__(self, db):
        self.db = db

    def __enter__(self):
        self.db.execute("begin immediate")

    def __exit__(self, kind, *_):
        self.db.execute("rollback" if kind else "commit")


def next_reset(period, reset_day, today):
    """The first day after today on which an allowance begins anew. The panel counts in the same way."""
    d = datetime.date.fromisoformat(today) + datetime.timedelta(days=1)
    while not (period == "day" or (period == "week" and d.isoweekday() % 7 == reset_day) or (period == "month" and d.day == reset_day)):
        d += datetime.timedelta(days=1)
    return d.isoformat()


def checked(answer):
    """Orders go into the settings of the kernel, so everything is checked first. One wrong value refuses them all."""
    def speed(v):
        return None if v is None else mbit(v)

    def number(v, most=MOST):
        if type(v) is not int or not 0 <= v <= most:
            raise ValueError("a number is out of range")
        return v

    def date(v):
        return datetime.date.fromisoformat(v).isoformat()
    if ipaddress.ip_network(answer["subnet"]) != NET4:
        raise ValueError(f"the panel expects the subnet {answer['subnet']}, this gateway uses {NET4}")
    devices, groups = {}, {}
    for d in answer["devices"]:
        host = d["host"]
        if type(host) is not int or not 2 <= host < NET4.num_addresses - 1 or not valid_key(d["key"]):
            raise ValueError("a device has a wrong address or key")
        devices[str(uuid.UUID(d["id"]))] = {"key": d["key"], "host": host, "down_mbit": speed(d["down_mbit"]), "up_mbit": speed(d["up_mbit"]), "group": str(int(d["group"]))}
    if len({d["host"] for d in devices.values()}) != len(answer["devices"]) or len({d["key"] for d in devices.values()}) != len(answer["devices"]):
        raise ValueError("two devices share an address or a key")
    for i, g in answer["groups"].items():
        if not {"day": g["reset_day"] is not None, "week": g["reset_day"] in range(7), "month": g["reset_day"] in range(1, 29)}.get(g["period"]):
            raise ValueError("an allowance has an unknown period")
        groups[str(int(i))] = {"left": number(g["left"]), "limit": number(g["limit"]), "slow_mbit": speed(g["slow_mbit"]), "start": date(g["start"]), "until": date(g["until"]),
                               "period": g["period"], "reset_day": number(g["reset_day"], 31)}
    return {"devices": devices, "groups": groups, "accepted": number(answer["accepted"], 1 << 62)}


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *_):
        return None  # The token goes to the configured address and nowhere else.


class Panel:
    def __init__(self):
        self.token = os.environ.get("NEXUS_PANEL_TOKEN", "")
        if not PANEL.startswith("https://") or len(self.token) < 20:
            raise SystemExit("NEXUS_PANEL_URL must begin with https:// and NEXUS_PANEL_TOKEN must be set.")
        # NEXUS_PANEL_CA names the certificate of a private authority. Certificates are always verified.
        self.open = urllib.request.build_opener(NoRedirect, urllib.request.HTTPSHandler(context=ssl.create_default_context(cafile=os.environ.get("NEXUS_PANEL_CA") or None))).open

    def sync(self, body):
        q = urllib.request.Request(f"{PANEL}/api/v1/gateway/sync", json.dumps(body).encode(), {"Authorization": f"Bearer {self.token}", "Content-Type": "application/json", "User-Agent": f"nexus-gateway/{VERSION}"})
        try:
            with self.open(q, timeout=5) as r:
                return checked(json.loads(r.read(4_000_000)))
        except urllib.error.HTTPError as e:
            raise ValueError(f"the panel answered {e.code}: {e.read(300).decode('utf-8', 'replace')}") from None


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
    set blocked {{ type ipv4_addr; }}
    set server {{ type ipv4_addr; }}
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
        iifname {WG} ip saddr @blocked reject comment "allowance used up"
        oifname {WG} ip daddr @blocked drop
        oifname {WG} ct state established,related accept
        iifname {WG} oifname {WG} reject comment "devices cannot reach each other"
        iifname {WG} meta nfproto ipv6 reject comment "no IPv6 here; fail fast instead of leaking"
        iifname {WG} ip daddr {{ {PRIVATE4} }} reject comment "no way into the server's networks"
        iifname {WG} ip daddr @server meta l4proto != {{ tcp, udp }} reject
        iifname {WG} ip daddr @server th dport != {{ 80, 443 }} reject comment "of this server only its websites, never a port that a firewall in front of it hides"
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
        self.shape = self.limits = None
        self.panel, self.reached, self.born = Panel() if PANEL else None, None, time.monotonic()
        self.every = float(os.environ.get("NEXUS_PANEL_SECONDS", "30"))
        self.sent = (time.monotonic(), 0, 0)
        self.dirty, self.own, self.own_next = False, None, 0.0
        if self.panel and any(not p["panel_id"] for p in self.store.peers()):
            raise SystemExit("This gateway has devices of its own. Give the panel a gateway with an empty data volume, or remove them first.")

    def up(self):
        run("ip", "link", "del", WG, check=False)
        run("ip", "link", "add", WG, "type", "wireguard")
        run("wg", "set", WG, "listen-port", str(PORT), "private-key", "/dev/stdin", stdin=server_key())
        run("ip", "address", "add", f"{NET4.network_address + 1}/{NET4.prefixlen}", "dev", WG)
        run("ip", "link", "set", WG, "mtu", str(MTU), "up")
        run("nft", "-f", "-", stdin=firewall())
        self.own, self.own_next = None, 0.0
        self.protect()
        self.store.db.execute("delete from counter")  # The new interface counts from zero.
        self.apply()

    def protect(self):
        """Keeps devices from the ports of this server that are reachable through its public address."""
        if time.monotonic() < self.own_next:
            return
        names = [os.environ.get("NEXUS_ENDPOINT", "").rpartition(":")[0], *os.environ.get("NEXUS_SERVER_ADDRESSES", "").replace(",", " ").split()]
        found, missing = set(self.own or ()), []
        for n in filter(None, names):
            try:
                found |= {x[4][0] for x in socket.getaddrinfo(n, None, socket.AF_INET)}
            except (OSError, UnicodeError):
                missing.append(n)
        self.own_next = time.monotonic() + (60 if missing else 3600)
        if missing and self.own is None:
            log("error", message=f"The address of {', '.join(missing)} is unknown, so ports of this server may be reachable for devices")
        if found != self.own:
            run("nft", "-f", "-", stdin="flush set inet nexus server\n" + (f"add element inet nexus server {{ {', '.join(sorted(found))} }}\n" if found else ""))
            self.own = found

    def apply(self):
        """Makes the running tunnel match the list of devices without interrupting the ones that stay."""
        peers = self.store.peers()
        conf = f"[Interface]\nPrivateKey = {server_key()}\nListenPort = {PORT}\n" + "".join(
            f"[Peer]\nPublicKey = {p['public_key']}\n{'PresharedKey = ' + p['psk'] + chr(10) if p['psk'] else ''}AllowedIPs = {NET4.network_address + p['host']}/32, {NET6.network_address + p['host']}/128\n" for p in peers)
        run("wg", "syncconf", WG, "/dev/stdin", stdin=conf)
        self.dirty = False
        self.limit()
        log("applied", devices=len(peers))

    def limit(self):
        """Speeds, and what happens to accounts that have used up their data."""
        out, peers, blocked = self.store.used_up(), [], []
        for p in map(dict, self.store.peers()):
            if p["account"] in out:
                slow = out[p["account"]]
                if slow is None:
                    blocked.append(str(NET4.network_address + p["host"]))
                else:
                    p["down_mbit"], p["up_mbit"] = min(p["down_mbit"] or slow, slow), min(p["up_mbit"] or slow, slow)
            peers.append(p)
        run("nft", "-f", "-", stdin="flush set inet nexus blocked\n" + (f"add element inet nexus blocked {{ {', '.join(blocked)} }}\n" if blocked else ""))
        shape = shaping(peers, self.total)
        if shape != self.shape:
            for dev in (WG, WAN):
                run("tc", "qdisc", "del", "dev", dev, "root", check=False)
            run("tc", "-batch", "-", stdin=shape)
            self.shape = shape
        if out != self.limits:
            log("allowances", used_up=len(out), blocked=len(blocked))
            self.limits = out

    def account(self):
        rows = [r.split("\t") for r in run("wg", "show", WG, "transfer").splitlines()]
        self.store.count({k: (int(rx), int(tx)) for k, rx, tx in rows})
        if self.limits is not None and self.store.used_up() != self.limits:
            self.limit()

    def exchange(self):
        """Sends usage and fetches orders. Whatever goes wrong here, the tunnel goes on as it is."""
        db, now = self.store.db, time.time()
        seen = {k: int(t) for k, t in (r.split("\t") for r in run("wg", "show", WG, "latest-handshakes").splitlines()) if int(t)}
        peers = self.store.peers()
        ages = {p["panel_id"]: max(0, int(now - seen[p["public_key"]])) for p in peers if p["public_key"] in seen}
        total = db.execute("select coalesce(sum(down),0) d, coalesce(sum(up),0) u from usage").fetchone()
        (t0, d0, u0), t1 = self.sent, time.monotonic()
        down, up = (max(0, n - o) * 8 / 1e6 / max(t1 - t0, 1) for n, o in ((total["d"], d0), (total["u"], u0)))
        self.sent = (t1, total["d"], total["u"])
        waiting = self.store.report()
        body = {"subnet": str(NET4), "public_key": run("wg", "pubkey", stdin=server_key()).strip(), "epoch": self.store.meta("epoch", secrets.token_hex(16)), "handshakes": ages,
                "batches": [{"seq": waiting[0], "usage": json.loads(waiting[1])}] if waiting else [],
                "health": {"devices": len(peers), "connected": sum(a < 180 for a in ages.values()), "down_mbit": round(down, 2), "up_mbit": round(up, 2), "total_mbit": self.total,
                           "line_use": round(max(down, up) / self.total, 3), "uptime": int(t1 - self.born), "version": VERSION}}
        try:
            orders = self.panel.sync(body)
        except (OSError, http.client.HTTPException, ValueError, KeyError, TypeError, AttributeError, OverflowError, argparse.ArgumentTypeError) as e:
            if self.reached is not False:
                log("panel", reached=False, message=f"{type(e).__name__}: {e}"[:300])
            self.reached = False
            return
        if not self.reached:
            log("panel", reached=True)
        self.reached = True
        self.store.confirmed(orders["accepted"])
        self.account()  # Counts the last bytes of devices that leave now.
        # Kept until it has worked. Otherwise one failure would leave a revoked device connected.
        self.dirty = self.store.follow(orders) or self.dirty
        if self.dirty:
            self.apply()
        else:
            self.limit()

    def serve(self):
        signal.signal(signal.SIGTERM, lambda *_: (self.stop.set(), self.wake.set()))
        signal.signal(signal.SIGINT, lambda *_: (self.stop.set(), self.wake.set()))
        signal.signal(signal.SIGHUP, lambda *_: self.wake.set())
        with open("/run/nexus-gateway.pid", "w") as f:
            f.write(str(os.getpid()))
        self.up()
        log("started", port=PORT, total_mbit=self.total, panel=bool(self.panel))
        turn = 0.0
        version, due = self.store.db.execute("pragma data_version").fetchone()[0], False
        while not self.stop.is_set():
            due = self.wake.wait(min(5, self.every) if self.panel else 30) or due
            self.wake.clear()
            try:
                self.account()
                self.protect()
                now = self.store.db.execute("pragma data_version").fetchone()[0]
                if not self.stop.is_set() and (due or now != version):  # Another process changed the list.
                    self.apply()
                    version, due = now, False  # Only now, so that a failed change is tried again.
                if self.panel and not self.stop.is_set() and time.monotonic() >= turn:
                    turn = time.monotonic() + self.every
                    self.exchange()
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
    if PANEL and o.cmd != "list":
        raise SystemExit("The panel manages the devices of this gateway.")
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
        peer = store.find(o.name)["id"]
        store.db.execute("begin immediate")
        store.db.execute("delete from usage where peer_id=?", (peer,))  # The number may be given to a new device.
        store.db.execute("delete from peer where id=?", (peer,))
        store.db.execute("commit")
        notify()
    else:
        seen = dict(r.split("\t") for r in run("wg", "show", WG, "latest-handshakes", check=False).splitlines())
        use = {r["peer_id"]: r for r in store.db.execute("select peer_id, sum(up) up, sum(down) down from usage group by peer_id")}
        for q in store.peers():
            u, h = use.get(q["id"]), int(seen.get(q["public_key"], 0))
            print(json.dumps({"name": q["name"], "address": str(NET4.network_address + q["host"]), "down_mbit": q["down_mbit"], "up_mbit": q["up_mbit"], "bytes_down": u["down"] if u else 0, "bytes_up": u["up"] if u else 0, "last_seen_seconds": int(time.time()) - h if h else None}))


if __name__ == "__main__":
    main()
