"""Runs the real container in closed Docker networks. Usage: python -m unittest -v  (in this folder, Docker needed)."""
import json
import os
import subprocess
import time
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
WEB, INSIDE, HOST = "203.0.113.80", "172.31.250.80", "203.0.113.90"
GET = "import socket;s=socket.create_connection(('{0}',{1}),3);print(s.recv(99).decode())"
DOWN = "import socket,time;s=socket.create_connection(('{0}',8001),5);t=time.monotonic();n=0\nwhile (d:=time.monotonic()-t)<{1}:\n b=s.recv(65536);n+=len(b) if d>1 else 0\nprint(n*8/1e6/({1}-1))"
UP = "import socket,time;s=socket.create_connection(('{0}',8002),5);t=time.monotonic()\nwhile time.monotonic()-t<{1}: s.sendall(bytes(16384))"


def docker(*a, stdin=None, check=True):
    r = subprocess.run(["docker", *a], input=stdin, capture_output=True, text=True, encoding="utf-8", timeout=100)
    if check and r.returncode:
        raise AssertionError(f"docker {' '.join(a)[:200]}: {r.stderr[-1500:]}{r.stdout[-500:]}")
    return r


def compose(*a, **k):
    return docker("compose", "-f", os.path.join(HERE, "compose.yml"), *a, **k)


def sh(service, script, **k):
    return compose("exec", "-T", service, "sh", "-ec", script, **k)


def py(service, code, **k):
    return compose("exec", "-T", service, "python3", "-c", code, **k)


def gw(*a, **k):
    return compose("exec", "-T", "gateway", "nexus-gateway", *a, **k)


def devices():
    return {d["name"]: d for d in map(json.loads, gw("list").stdout.splitlines())}


def connect(service, conf):
    address = next(l for l in conf.splitlines() if l.startswith("Address")).split("= ")[1].split("/")[0]
    keep = "\n".join(l for l in conf.splitlines() if not l.startswith(("Address", "DNS", "MTU")))
    sh(service, f"ip link del wg0 2>/dev/null || true; ip link add wg0 type wireguard; cat > /tmp/c; wg setconf wg0 /tmp/c; ip address add {address}/32 dev wg0; ip link set wg0 mtu 1420 up;"
       f"for n in {WEB} {INSIDE} {HOST} 10.86.0.0/24 169.254.169.254; do ip route add $n dev wg0; done", stdin=keep)
    return address


def eventually(f, seconds=12):
    end = time.monotonic() + seconds
    while True:
        try:
            if v := f():
                return v
        except AssertionError:
            if time.monotonic() > end:
                raise
        if time.monotonic() > end:
            raise AssertionError("did not happen in time")
        time.sleep(0.3)


class GatewayTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        compose("down", "-v", "--remove-orphans")  # Only this test's own project.
        compose("up", "-d", "--build")
        eventually(lambda: gw("health", check=False).returncode == 0, 20)
        cls.conf_a = gw("add", "Laptop", "--down", "8", "--up", "4").stdout
        key = sh("b", "umask 077; wg genkey > /tmp/k; wg pubkey < /tmp/k").stdout.strip()
        cls.conf_b = gw("add", "Phone", "--public-key", key).stdout
        assert "PUT-THE-PRIVATE-KEY" in cls.conf_b
        cls.ip_a = connect("a", cls.conf_a)
        cls.ip_b = connect("b", cls.conf_b.replace("PUT-THE-PRIVATE-KEY-OF-THE-DEVICE-HERE", sh("b", "cat /tmp/k").stdout.strip()))
        for s in "ab":
            eventually(lambda s=s: py(s, GET.format(WEB, 8000)).stdout)

    @classmethod
    def tearDownClass(cls):
        if os.environ.get("KEEP") != "1":
            compose("down", "-v")

    def blocked(self, service, host, port=8000):
        r = py(service, GET.format(host, port), check=False)
        self.assertNotEqual(r.returncode, 0, f"{service} reached {host}:{port}")

    def test_1_websites_see_the_gateway_and_not_the_device(self):
        self.assertEqual(py("a", GET.format(WEB, 8000)).stdout.strip(), "203.0.113.2")
        self.assertEqual(py("b", GET.format(WEB, 8000)).stdout.strip(), "203.0.113.2")
        self.assertLess(devices()["Laptop"]["last_seen_seconds"], 60)

    def test_2_no_way_to_the_server_or_other_devices(self):
        self.assertEqual(py("gateway", GET.format(INSIDE, 8000)).stdout.strip(), "172.31.250.2", "the gateway itself has a route, so a block means something")
        self.blocked("a", INSIDE)
        self.blocked("a", self.ip_b)
        self.blocked("a", "10.86.0.1", 22)
        self.blocked("a", "169.254.169.254", 80)
        self.assertEqual(py("gateway", GET.format(HOST, 8000)).stdout.strip(), "203.0.113.2")
        self.blocked("a", HOST)  # A port that only a firewall in front of the server hides.
        self.assertEqual(py("a", GET.format(HOST, 443)).stdout.strip(), "203.0.113.2")  # Its websites stay reachable.

    def test_3_speed_limits_of_each_device(self):
        # Side by side: one device's limit must not depend on what the other one does.
        both = [subprocess.Popen(["docker", "compose", "-f", os.path.join(HERE, "compose.yml"), "exec", "-T", s, "python3", "-c", DOWN.format(WEB, 6)], stdout=subprocess.PIPE, text=True) for s in "ab"]
        a, b = (float(p.communicate(timeout=60)[0]) for p in both)
        print(f"\n    download: limited to 8 -> {a:.2f}; no own limit, 60 in total -> {b:.2f} Mbit/s")
        self.assertTrue(6.8 < a < 8.4, a)
        self.assertTrue(38 < b and a + b < 63, b)
        py("a", UP.format(WEB, 6))
        up = float(eventually(lambda: [l for l in compose("logs", "--no-log-prefix", "web").stdout.splitlines() if l.startswith("UP")])[-1].split()[1])
        print(f"    upload: limited to 4 -> {up:.2f} Mbit/s")
        self.assertTrue(3.2 < up < 4.4, up)

    def test_4_usage_survives_a_restart_without_counting_twice(self):
        gw("limit", "Laptop", "--down", "50")
        py("a", DOWN.format(WEB, 3))
        compose("restart", "gateway")
        eventually(lambda: gw("health", check=False).returncode == 0)
        first = devices()["Laptop"]["bytes_down"]
        self.assertGreater(first, 1_000_000, "counted at the stop")
        eventually(lambda: py("a", GET.format(WEB, 8000)).stdout, 30)
        compose("restart", "gateway")
        eventually(lambda: gw("health", check=False).returncode == 0)
        self.assertLess(devices()["Laptop"]["bytes_down"] - first, 100_000)
        self.assertEqual(devices()["Laptop"]["down_mbit"], 50)

    def test_5_a_removed_device_is_cut_and_the_others_stay(self):
        eventually(lambda: py("b", GET.format(WEB, 8000)).stdout, 30)
        gw("remove", "laptop")
        eventually(lambda: py("a", GET.format(WEB, 8000), check=False).returncode != 0)
        self.assertEqual(py("b", GET.format(WEB, 8000)).stdout.strip(), "203.0.113.2")
        self.assertEqual(list(devices()), ["Phone"])
        self.assertEqual(gw("remove", "laptop", check=False).returncode, 1)

    def test_6_container_is_confined(self):
        i = json.loads(docker("inspect", compose("ps", "-q", "gateway").stdout.strip()).stdout)[0]["HostConfig"]
        self.assertFalse(i["Privileged"])
        self.assertEqual([c.removeprefix("CAP_") for c in i["CapAdd"]], ["NET_ADMIN"])
        self.assertEqual(i["CapDrop"], ["ALL"])
        self.assertTrue(i["ReadonlyRootfs"])

    def test_7_private_keys_of_devices_are_not_stored(self):
        private = next(l for l in self.conf_a.splitlines() if l.startswith("PrivateKey")).split("= ")[1]
        self.assertNotEqual(sh("gateway", f"grep -rF '{private}' /data", check=False).returncode, 0)
        self.assertEqual(sh("gateway", "stat -c %a /data/server.key /data/gateway.db").stdout.split(), ["600", "600"])

    def test_8_bad_input_changes_nothing(self):
        before = devices()
        for a in (["add", "x; rm -rf /"], ["add", "Phone"], ["add", "New", "--public-key", "abc"], ["add", "New", "--down", "0"], ["limit", "Nobody", "--down", "5"]):
            self.assertNotEqual(gw(*a, check=False).returncode, 0, a)
        self.assertEqual({k: v["address"] for k, v in devices().items()}, {k: v["address"] for k, v in before.items()})


if __name__ == "__main__":
    unittest.main()
