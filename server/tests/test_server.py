"""
The panel and two gateways together, in closed Docker networks. Usage: python -m unittest -v  (in this folder, Docker needed).
Each test stands on the one before it, as in the life of a device, so the first failure ends the run.
"""
import json
import os
import secrets
import subprocess
import sys
import time
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "gateway", "tests"))
from test_gateway import DOWN, GET, UP, eventually  # noqa: E402

SITE = "203.0.113.80"
FILES = ["-f", os.path.join(HERE, "compose.yml")]
ENV = os.environ | {"NEXUS_HOSTS": "panel.test", "NEXUS_SECRET_KEY": secrets.token_urlsafe(48), "NEXUS_DB_PASSWORD": secrets.token_urlsafe(24), "NEXUS_ENDPOINT": "unused:1", "TRAEFIK_TAG": os.environ.get("TRAEFIK_TAG", "v3.6")}
FETCH = "import socket\ns=socket.create_connection(('{0}',8001),5);s.settimeout(5);n=0\nwhile n<{1}: n+=len(s.recv(65536))\nprint(n)"


def compose(*a, stdin=None, check=True, seconds=100):
    r = subprocess.run(["docker", "compose", *FILES, *a], input=stdin, capture_output=True, text=True, encoding="utf-8", timeout=seconds, env=ENV)
    if check and r.returncode:
        raise AssertionError(f"compose {' '.join(a)[:200]}: {r.stderr[-1500:]}{r.stdout[-500:]}")
    return r


def sh(service, script, **k):
    return compose("exec", "-T", service, "sh", "-ec", script, **k).stdout.strip()


def py(service, code, **k):
    return compose("exec", "-T", service, "python3", "-c", code, **k)


def panel(code):
    """Runs a few lines inside the panel, as an administrator would in its pages."""
    head = "from fleet.models import *\nfrom fleet import services as f\nfrom django.db.models import Sum\n"
    return compose("exec", "-T", "web", "python", "manage.py", "shell", "-v", "0", "-c", head + code).stdout.strip()


def reach(service, seconds=3):
    r = py(service, GET.format(SITE, 8000).replace(",3)", f",{seconds})"), check=False)
    return r.stdout.strip() if r.returncode == 0 else None


def speed(service, code=DOWN, seconds=4):
    return float(py(service, code.format(SITE, seconds)).stdout)


class Device:
    def __init__(self, box):
        self.box, self.pem, self.id = box, None, None
        self.new_key()

    def new_key(self):
        self.private = sh(self.box, "wg genkey")
        self.public = sh(self.box, "wg pubkey", stdin=self.private)

    def call(self, method, path, body=None):
        r = json.loads(compose("exec", "-T", "pc", "python", "/pc.py", stdin=json.dumps({"key": self.pem, "id": self.id, "method": method, "path": "/api/v1/" + path, "body": body})).stdout)
        self.pem = r["key"]
        return r["status"], r["body"]

    def enroll(self, code):
        status, state = self.call("POST", "enroll", {"code": code, "name": self.box, "wg_public_key": self.public, "version": "1.2.0"})
        self.id = state.get("id")
        return status, state

    def state(self):
        status, state = self.call("GET", "device")
        assert status == 200, state
        return state

    def connect(self, tunnel):
        conf = f"[Interface]\nPrivateKey = {self.private}\n[Peer]\nPublicKey = {tunnel['public_key']}\nAllowedIPs = 0.0.0.0/0\nEndpoint = {tunnel['endpoint']}\nPersistentKeepalive = 5\n"
        self.address = tunnel["addresses"][0].split("/")[0]
        sh(self.box, f"ip link del wg0 2>/dev/null || true; ip link add wg0 type wireguard; cat > /tmp/c; wg setconf wg0 /tmp/c; rm /tmp/c; ip address add {self.address}/32 dev wg0; ip link set wg0 mtu {tunnel['mtu']} up; ip route add {SITE} dev wg0; ip route add 10.86.0.0/23 dev wg0", stdin=conf)


class ServerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        root = os.path.dirname(HERE)
        jobs = [subprocess.Popen(["docker", "build", "-q", *a], stdout=subprocess.DEVNULL) for a in (["-t", "nexus-panel:test", "--target", "build", f"{root}/control"], ["-t", "nexus-panel:final", f"{root}/control"], ["-t", "nexus-gateway:test", f"{root}/gateway"])]
        assert not any([j.wait(280) for j in jobs]), "the images could not be built"
        compose("down", "-v", "--remove-orphans")  # Only this test's own project.
        compose("up", "-d", "--wait", "db", "redis", "web")
        compose("up", "-d", "proxy", "a", "b", "pc", "site")
        for n, name in (("1", "One"), ("2", "Two")):
            ENV[f"TOKEN{n}"] = compose("exec", "-T", "web", "python", "manage.py", "add_gateway", name, f"203.0.113.{int(n) + 1}:51820", "--subnet", f"10.8{int(n) + 5}.0.0").stdout.strip()
        compose("up", "-d", "gateway1")
        panel("p=Policy.objects.create(name='P',down_mbit=8,up_mbit=4)\nAccount.objects.create(name='Family',policy=p)")
        cls.a, cls.b = Device("a"), Device("b")

    @classmethod
    def tearDownClass(cls):
        if os.environ.get("NEXUS_KEEP") != "1":
            compose("down", "-v")

    def run(self, result=None):
        if result.failures or result.errors:
            result.stop()
            return result
        return super().run(result)

    # ---- Helpers ----

    def total(self, name="a"):
        d, u = panel(f"x=Usage.objects.filter(device__name='{name}').aggregate(d=Sum('down'),u=Sum('up'))\nprint(x['d'] or 0, x['u'] or 0)").split()
        return int(d) + int(u)

    def at_gateway(self, service="gateway1", device=None):
        rows = [json.loads(x) for x in sh(service, "nexus-gateway list").splitlines()]
        return sum(r["bytes_down"] + r["bytes_up"] for r in rows if r["name"] == (device or self.a).id)

    def agree(self, *services):
        """The panel has counted exactly what the gateways have counted, while small keepalives go on."""
        return abs(sum(self.at_gateway(s) for s in services) - self.total()) < 2000

    # ---- The life of a device ----

    def test_01_a_device_enrols_waits_and_connects(self):
        eventually(lambda: panel("print(sum(g.online for g in Gateway.objects.all()))") == "1", 20)
        code = panel("print(f.new_code(Account.objects.get(), None)[1])")
        status, state = self.a.enroll(code)
        self.assertEqual((status, state["status"], state["tunnel"]), (201, "pending", None))
        self.assertEqual(self.b.enroll(code)[0], 403)
        self.assertEqual(self.b.enroll(panel("print(f.new_code(Account.objects.get(), None, approve=True)[1])"))[1]["status"], "active")
        panel("f.approve(Device.objects.get(name='a'), 'test')")
        self.a.connect(self.a.state()["tunnel"])
        self.b.connect(self.b.state()["tunnel"])
        self.assertEqual(eventually(lambda: reach("a"), 15), "203.0.113.2")
        self.assertEqual(eventually(lambda: reach("b"), 15), "203.0.113.2")
        self.assertNotEqual(sh("a", f"ping -c1 -W1 {self.b.address} >/dev/null 2>&1 && echo yes || echo no"), "yes")

    def test_02_speeds_of_the_panel_hold_and_change_without_a_new_connection(self):
        down = speed("a")
        self.assertTrue(6.5 < down < 8.5, down)
        panel("Policy.objects.update(down_mbit=3)")
        time.sleep(5)
        down = speed("a")
        self.assertTrue(2.3 < down < 3.3, down)
        panel("Policy.objects.update(down_mbit=None,up_mbit=None)")
        eventually(lambda: speed("a", seconds=3) > 25, 15)

    def test_03_usage_arrives_exactly(self):
        before = self.total()
        py("a", FETCH.format(SITE, 5_000_000))
        eventually(lambda: self.agree("gateway1"), 15)
        self.assertGreater(self.total() - before, 5_000_000)

    def test_04_tunnels_go_on_while_the_panel_is_away(self):
        for part in ("web", "db"):
            with self.subTest(away=part):
                compose("stop", "-t", "3", part)
                py("a", FETCH.format(SITE, 3_000_000))
                time.sleep(3)
                compose("start", part)
                eventually(lambda: self.agree("gateway1"), 40)
        compose("stop", "-t", "3", "web")
        compose("restart", "-t", "5", "gateway1")  # Starts with the devices that it remembers.
        self.assertEqual(eventually(lambda: reach("a"), 30), "203.0.113.2")
        py("a", FETCH.format(SITE, 2_000_000))
        compose("start", "web")
        eventually(lambda: self.agree("gateway1"), 40)

    def test_05_without_redis_gateways_work_and_devices_wait(self):
        compose("stop", "-t", "3", "redis")
        self.assertEqual(self.a.call("GET", "device")[0], 503)
        py("a", FETCH.format(SITE, 1_000_000))
        eventually(lambda: self.agree("gateway1"), 20)
        compose("start", "redis")
        eventually(lambda: self.a.call("GET", "device")[0] == 200, 15)

    def test_06_an_allowance_ends_also_without_the_panel(self):
        panel("Policy.objects.update(quota_bytes=f.allowance(Account.objects.get()).used+6_000_000,action='block')")
        time.sleep(4)
        compose("stop", "-t", "3", "web")
        r = py("a", FETCH.format(SITE, 60_000_000), check=False)  # One download that is running already is ended too.
        self.assertNotEqual(r.returncode, 0)
        eventually(lambda: reach("a", 1) is None, 10)
        self.assertIsNone(reach("b", 1))  # The allowance belongs to the account.
        compose("start", "web")
        eventually(lambda: panel("print(Event.objects.filter(action='allowance.used_up').count())") == "1", 40)
        self.assertTrue(self.a.state()["allowance"]["used_up"])
        panel("Policy.objects.update(action='slow',slow_mbit=1)")
        eventually(lambda: reach("a", 1), 15)
        down = speed("a", seconds=5)
        self.assertTrue(0.6 < down < 1.2, down)
        panel("Policy.objects.update(quota_bytes=None)")
        eventually(lambda: speed("a", seconds=3) > 25, 15)

    def test_07_a_new_key_replaces_the_old_one(self):
        self.a.new_key()
        status, state = self.a.call("POST", "device/key", {"wg_public_key": self.a.public})
        self.assertEqual(status, 200)
        eventually(lambda: reach("a", 1) is None, 10)
        self.a.connect(state["tunnel"])
        eventually(lambda: reach("a"), 15)
        eventually(lambda: self.agree("gateway1"), 15)

    def test_08_a_device_moves_when_its_gateway_dies(self):
        compose("up", "-d", "gateway2")
        eventually(lambda: panel("print(Gateway.objects.get(name='Two').online)") == "True", 20)
        py("a", FETCH.format(SITE, 2_000_000))
        time.sleep(6)
        compose("kill", "gateway1")
        tunnel = eventually(lambda: (t := self.a.state()["tunnel"])["gateway_name"] == "Two" and t, 25)
        self.a.connect(tunnel)
        self.assertEqual(eventually(lambda: reach("a"), 15), "203.0.113.3")
        py("a", FETCH.format(SITE, 2_000_000))
        before = self.total()
        compose("start", "gateway1")
        time.sleep(8)
        self.assertGreaterEqual(self.total(), before)
        self.assertEqual(sh("gateway1", "nexus-gateway list | grep -c " + self.a.id + " || true"), "0")  # Served by one gateway only.

    def test_09_suspended_and_revoked_devices_are_out(self):
        panel("f.suspend(Device.objects.get(name='a'), 'test')")
        eventually(lambda: reach("a", 1) is None, 10)
        panel("f.approve(Device.objects.get(name='a'), 'test')")
        eventually(lambda: reach("a"), 20)
        panel("f.revoke(Device.objects.get(name='a'), 'test')")
        eventually(lambda: reach("a", 1) is None, 10)
        self.assertEqual(self.a.call("GET", "device")[1]["error"], "revoked")

    def test_10_a_gateway_talks_only_to_the_right_panel(self):
        code = "import importlib.machinery as m,importlib.util as u\nl=m.SourceFileLoader('g','/usr/local/bin/nexus-gateway');g=u.module_from_spec(u.spec_from_loader('g',l));l.exec_module(g)\ntry: g.Panel().sync({})\nexcept Exception as e: print(repr(e))"
        self.assertIn("CERTIFICATE_VERIFY_FAILED", sh("gateway1", 'unset NEXUS_PANEL_CA; python3 -c "$(cat)"', stdin=code))
        self.assertIn("The panel manages", compose("exec", "-T", "gateway1", "nexus-gateway", "add", "x", check=False).stderr)

    def test_11_nothing_about_the_visited_sites_is_kept(self):
        for service in ("gateway1", "gateway2"):
            self.assertEqual(compose("exec", "-T", service, "python3", "-c", f"import glob;print(any(b'{SITE}' in open(f,'rb').read() for f in glob.glob('/data/*')))").stdout.strip(), "False")
        self.assertNotIn(SITE, compose("exec", "-T", "db", "pg_dump", "-U", "nexus", "nexus").stdout)
        self.assertNotIn(SITE, compose("logs", "--no-color", "gateway1", "gateway2", "web").stdout)


if __name__ == "__main__":
    unittest.main()
