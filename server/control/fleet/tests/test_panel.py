import ast
import base64
import datetime as dt
import gettext
import hashlib
import json
import secrets
import threading
import time
import uuid

import redis
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from django.conf import settings
from django.contrib.auth.models import Group, Permission
from django.core.cache import cache
from django.core.management import call_command
from django.db import connection
from django.contrib import admin
from django.core.exceptions import ValidationError
from django.test import RequestFactory, TestCase, TransactionTestCase, override_settings
from django.utils import timezone
from unittest import mock

from fleet import services
from fleet.models import Account, Device, EnrollmentCode, Event, Gateway, Policy, Usage, User
from fleet.admin import GatewayAdmin
from fleet.services import Refused


def wg_key():
    return base64.b64encode(secrets.token_bytes(32)).decode()


class Pc:
    """A device as the Windows client behaves: it keeps its key and signs each request."""

    def __init__(self, client):
        self.http, self.key, self.wg, self.id = client, ec.generate_private_key(ec.SECP256R1()), wg_key(), ""
        self.public = base64.b64encode(self.key.public_key().public_bytes(serialization.Encoding.DER, serialization.PublicFormat.SubjectPublicKeyInfo)).decode()

    def enroll(self, code, name="PC"):
        r = self.http.post("/api/v1/enroll", {"code": code, "name": name, "signing_key": self.public, "wg_public_key": self.wg, "version": "1.2.0"}, content_type="application/json")
        self.id = r.json().get("id", "")
        return r

    def headers(self, method, path, body, stamp=None, nonce=None):
        stamp, nonce = str(stamp or int(time.time())), nonce or secrets.token_hex(16)
        text = "\n".join([method, path, stamp, nonce, hashlib.sha256(body).hexdigest()]).encode()
        return {"X-Nexus-Device": self.id, "X-Nexus-Time": stamp, "X-Nexus-Nonce": nonce, "X-Nexus-Signature": base64.b64encode(self.key.sign(text, ec.ECDSA(hashes.SHA256()))).decode()}

    def call(self, method, path, data=None, headers=None):
        body = json.dumps(data).encode() if data is not None else b""
        return self.http.generic(method, path, body, content_type="application/json", headers=headers or self.headers(method, path, body))


class Setup:
    def make(self):
        cache.clear()
        call_command("setup_roles", stdout=mock.Mock())
        self.owner = User.objects.create_superuser("owner", password="a long pass phrase")
        self.policy = Policy.objects.create(name="Home", down_mbit=20, up_mbit=5, quota_bytes=10_000_000, action="block")
        self.account = Account.objects.create(name="Family", policy=self.policy, max_devices=3)
        self.gateway, self.token = self.new_gateway("Frankfurt", "10.86.0.0")
        self.sync()

    def new_gateway(self, name, subnet):
        g = Gateway.objects.create(name=name, endpoint=f"{name.lower()}.example.com:51820", subnet=subnet)
        g.test_key = wg_key()
        return g, services.new_gateway_token(g, "test")

    def code(self, **more):
        return services.new_code(self.account, self.owner, **more)[1]

    def pc(self, name="PC", approve=True):
        pc = Pc(self.client)
        self.assertEqual(pc.enroll(self.code(approve=approve), name).status_code, 201)
        return pc

    def sync(self, gateway=None, token=None, batches=(), epoch="a" * 32, **more):
        g = gateway or self.gateway
        return self.client.post("/api/v1/gateway/sync", {"public_key": g.test_key, "epoch": epoch, "batches": list(batches), **more}, content_type="application/json", headers={"Authorization": f"Bearer {token or self.token}"})

    def usage(self, pc, down, seq, day=None, up=0):
        return {"seq": seq, "usage": [{"id": pc.id, "day": str(day or timezone.now().date()), "down": down, "up": up}]}


@override_settings(SECURE_SSL_REDIRECT=False)
class PanelTests(Setup, TestCase):
    def setUp(self):
        self.make()

    # ---- Enrolment --------------------------------------------------------------------------------------------------

    def test_a_new_device_waits_for_approval(self):
        pc = self.pc(approve=False)
        state = pc.call("GET", "/api/v1/device").json()
        self.assertEqual((state["status"], state["tunnel"]), ("pending", None))
        self.assertEqual(self.sync().json()["devices"], [])
        services.approve(Device.objects.get(pk=pc.id), self.owner)
        state = pc.call("GET", "/api/v1/device").json()
        self.assertEqual((state["status"], state["tunnel"]["addresses"], state["tunnel"]["public_key"]), ("active", ["10.86.0.2/32", "fd86:6e78::2/128"], self.gateway.test_key))
        self.assertEqual([d["key"] for d in self.sync().json()["devices"]], [pc.wg])

    def test_a_code_works_once_and_not_for_ever(self):
        code = self.code()
        self.assertEqual(Pc(self.client).enroll(code).status_code, 201)
        self.assertEqual(Pc(self.client).enroll(code).status_code, 403)
        late = self.code()
        EnrollmentCode.objects.update(expires=timezone.now())
        self.assertEqual(Pc(self.client).enroll(late).status_code, 403)

    def test_a_code_may_be_typed_carelessly(self):
        with mock.patch.object(services.secrets, "choice", side_effect="01AB01AB01AB"):
            self.code()
        self.assertEqual(Pc(self.client).enroll(" oiab olab-01ab ").status_code, 201)

    def test_an_account_has_a_limit_and_revoked_devices_do_not_count(self):
        pcs = [self.pc(f"PC {i}") for i in range(3)]
        self.assertEqual(Pc(self.client).enroll(self.code()).json()["error"], "devices")
        services.revoke(Device.objects.get(pk=pcs[0].id), self.owner)
        self.assertEqual(Pc(self.client).enroll(self.code()).status_code, 201)

    def test_keys_are_never_shared_between_devices(self):
        a, b = self.pc(), Pc(self.client)
        b.wg = a.wg
        self.assertEqual(b.enroll(self.code()).json()["error"], "key")
        self.assertEqual(self.pc("Other").call("POST", "/api/v1/device/key", {"wg_public_key": a.wg}).status_code, 409)

    def test_broken_keys_and_names_are_refused(self):
        for field, value in (("public", "x" * 40), ("wg", "A" * 44)):
            pc = Pc(self.client)
            setattr(pc, field, value)
            self.assertEqual(pc.enroll(self.code()).status_code, 400, field)
        self.assertEqual(Pc(self.client).enroll(self.code(), "<script>").status_code, 400)

    # ---- Signatures -------------------------------------------------------------------------------------------------

    def test_a_request_needs_the_key_of_the_device(self):
        a, b = self.pc("A"), self.pc("B")
        b.id = a.id
        self.assertEqual(b.call("GET", "/api/v1/device").json()["error"], "signature")
        self.assertEqual(self.client.get("/api/v1/device").status_code, 401)

    def test_a_captured_request_is_worthless(self):
        pc = self.pc()
        h = pc.headers("GET", "/api/v1/device", b"")
        self.assertEqual(pc.call("GET", "/api/v1/device", headers=h).status_code, 200)
        self.assertEqual(pc.call("GET", "/api/v1/device", headers=h).json()["error"], "replay")
        self.assertEqual(pc.call("DELETE", "/api/v1/device", headers=pc.headers("GET", "/api/v1/device", b"")).json()["error"], "signature")
        body = pc.headers("POST", "/api/v1/device/key", b'{"wg_public_key":"x"}')
        self.assertEqual(pc.call("POST", "/api/v1/device/key", {"wg_public_key": wg_key()}, body).json()["error"], "signature")
        for shift in (-400, 400):
            self.assertEqual(pc.call("GET", "/api/v1/device", headers=pc.headers("GET", "/api/v1/device", b"", int(time.time()) + shift)).json()["error"], "clock")

    def test_a_revoked_device_is_out_at_once_and_for_ever(self):
        pc = self.pc()
        services.revoke(Device.objects.get(pk=pc.id), self.owner)
        self.assertEqual(pc.call("GET", "/api/v1/device").json()["error"], "revoked")
        self.assertEqual(self.sync().json()["devices"], [])
        with self.assertRaises(Refused):
            services.approve(Device.objects.get(pk=pc.id), self.owner)

    def test_a_suspended_device_comes_back_with_its_address(self):
        pc = self.pc()
        d = Device.objects.get(pk=pc.id)
        services.suspend(d, self.owner)
        self.assertEqual((self.sync().json()["devices"], pc.call("GET", "/api/v1/device").json()["tunnel"]), ([], None))
        services.approve(d, self.owner)
        self.assertEqual(pc.call("GET", "/api/v1/device").json()["tunnel"]["addresses"][0], "10.86.0.2/32")

    def test_a_new_key_replaces_the_old_one_at_the_gateway(self):
        pc = self.pc()
        new = wg_key()
        self.assertEqual(pc.call("POST", "/api/v1/device/key", {"wg_public_key": new}).json()["wg_public_key"], new)
        self.assertEqual([d["key"] for d in self.sync().json()["devices"]], [new])

    # ---- Usage and allowances ---------------------------------------------------------------------------------------

    def test_a_report_that_is_sent_twice_counts_once(self):
        pc = self.pc()
        for _ in range(3):
            self.assertEqual(self.sync(batches=[self.usage(pc, 1000, 1), self.usage(pc, 500, 2, up=7)]).json()["accepted"], 2)
        u = Usage.objects.get()
        self.assertEqual((u.down, u.up), (1500, 7))

    def test_a_gateway_that_lost_its_store_starts_a_new_count(self):
        pc = self.pc()
        self.sync(batches=[self.usage(pc, 1000, 9)])
        self.assertEqual(self.sync(batches=[self.usage(pc, 10, 1)], epoch="b" * 32).json()["accepted"], 1)
        self.assertEqual(Usage.objects.get().down, 1010)

    def test_the_allowance_belongs_to_the_account(self):
        pc = self.pc()
        self.sync(batches=[self.usage(pc, 9_000_000, 1)])
        services.revoke(Device.objects.get(pk=pc.id), self.owner)
        again = self.pc("Installed again")
        orders = self.sync(batches=[self.usage(again, 2_000_000, 2)]).json()
        self.assertEqual(orders["groups"][str(self.account.pk)], {"left": 0, "limit": 10_000_000, "slow_mbit": None, "start": str(services.allowance(self.account).start), "until": str(services.allowance(self.account).end), "period": "month", "reset_day": 1})
        self.assertTrue(again.call("GET", "/api/v1/device").json()["allowance"]["used_up"])
        self.sync(batches=[self.usage(again, 1, 3)])
        self.assertEqual(Event.objects.filter(action="allowance.used_up").count(), 1)

    def test_slowing_down_changes_the_speed_that_the_device_sees(self):
        Policy.objects.update(action="slow", slow_mbit=2)
        pc = self.pc()
        self.assertEqual(self.sync(batches=[self.usage(pc, 10_000_000, 1)]).json()["groups"][str(self.account.pk)]["slow_mbit"], 2)
        state = pc.call("GET", "/api/v1/device").json()
        self.assertEqual((state["down_mbit"], state["up_mbit"]), (2, 2))

    def test_old_usage_is_outside_of_the_period(self):
        pc = self.pc()
        self.sync(batches=[self.usage(pc, 9_000_000, 1, timezone.now().date() - dt.timedelta(days=40))])
        self.assertEqual(services.allowance(self.account).used, 0)

    def test_periods(self):
        d = dt.date
        for period, reset, today, start, end in [
            ("day", 1, d(2026, 3, 1), d(2026, 3, 1), d(2026, 3, 2)),
            ("week", 0, d(2026, 12, 27), d(2026, 12, 27), d(2027, 1, 3)),  # A Sunday.
            ("week", 6, d(2026, 12, 28), d(2026, 12, 26), d(2027, 1, 2)),
            ("month", 1, d(2026, 12, 28), d(2026, 12, 1), d(2027, 1, 1)),
            ("month", 28, d(2026, 3, 5), d(2026, 2, 28), d(2026, 3, 28)),
            ("month", 28, d(2027, 1, 1), d(2026, 12, 28), d(2027, 1, 28)),
        ]:
            p = Policy(period=period, reset_day=reset)
            self.assertEqual((services.period_start(p, today), services.period_end(p, start)), (start, end), (period, reset, today))

    # ---- Gateways ---------------------------------------------------------------------------------------------------

    def test_a_gateway_needs_its_token(self):
        self.assertEqual(self.sync(token="x" * 43).status_code, 401)
        old = self.token
        self.token = services.new_gateway_token(self.gateway, "test")
        self.assertEqual((self.sync(token=old).status_code, self.sync().status_code), (401, 200))
        self.pc()
        self.assertEqual(len(self.sync().json()["devices"]), 1)
        Gateway.objects.update(enabled=False)
        self.assertEqual(self.sync().json()["devices"], [])

    def test_a_gateway_works_without_redis(self):
        pc = self.pc()
        with mock.patch("django.core.cache.backends.redis.RedisCacheClient.get_client", side_effect=redis.ConnectionError("away")):
            self.assertEqual(self.sync(batches=[self.usage(pc, 5, 1)]).status_code, 200)
            r = pc.call("GET", "/api/v1/device")
        self.assertEqual((r.status_code, r.json()["error"], r["Retry-After"]), (503, "busy", "30"))

    def test_a_silent_gateway_hands_its_devices_over(self):
        pc = self.pc()
        other, token = self.new_gateway("Paris", "10.87.0.0")
        Gateway.objects.filter(pk=self.gateway.pk).update(last_seen=timezone.now() - dt.timedelta(minutes=5))
        self.assertEqual(pc.call("GET", "/api/v1/device").json()["tunnel"]["gateway_name"], "Frankfurt")  # Nothing better exists yet.
        self.sync(other, token)
        # Paris has just come back itself, as after a pause of the panel. That proves nothing about Frankfurt.
        self.assertEqual(pc.call("GET", "/api/v1/device").json()["tunnel"]["gateway_name"], "Frankfurt")
        Gateway.objects.filter(pk=other.pk).update(contact_since=timezone.now() - dt.timedelta(minutes=5))
        self.sync(other, token)
        tunnel = pc.call("GET", "/api/v1/device").json()["tunnel"]
        self.assertEqual((tunnel["gateway_name"], tunnel["addresses"][0]), ("Paris", "10.87.0.2/32"))
        self.assertEqual((len(self.sync().json()["devices"]), len(self.sync(other, token).json()["devices"])), (0, 1))
        self.assertTrue(Event.objects.filter(action="device.failover").exists())

    def test_a_gateway_with_another_subnet_does_not_count_as_working(self):
        before = Gateway.objects.get(pk=self.gateway.pk).last_seen
        r = self.sync(subnet="10.99.0.0/24")
        self.assertEqual((r.status_code, r.json()["error"]), (409, "subnet"))
        self.assertEqual(Gateway.objects.get(pk=self.gateway.pk).last_seen, before)
        self.assertEqual(self.sync(subnet="10.86.0.0/24").status_code, 200)
        with self.assertRaises(ValidationError):
            Gateway(name="Wrong", endpoint="a.example:1", subnet="10.86.0.5").full_clean()

    def test_huge_requests_are_refused_unread(self):
        r = self.client.post("/api/v1/enroll", b"x" * (1024 * 1024 + 1), content_type="application/json")
        self.assertEqual((r.status_code, r.json()["error"]), (413, "size"))

    def test_saving_in_the_admin_keeps_what_changed_meanwhile(self):
        pc = self.pc()
        page = GatewayAdmin(Gateway, admin.site)
        request = RequestFactory().post("/")
        request.user = User.objects.create_superuser("root2", password="a-long-password-1")
        old = Gateway.objects.get(pk=self.gateway.pk)
        self.sync(batches=[self.usage(pc, 5, 1)])
        form = page.get_form(request, old)({**{f: getattr(old, f) for f in page.get_form(request, old).base_fields}, "region": "Berlin"}, instance=old)
        self.assertTrue(form.is_valid(), form.errors)
        page.save_model(request, form.save(commit=False), form, True)
        self.gateway.refresh_from_db()
        self.assertEqual((self.gateway.region, self.gateway.sequence), ("Berlin", 1))

    def test_a_device_chooses_the_gateway_that_it_measured(self):
        pc = self.pc()
        other, token = self.new_gateway("Paris", "10.87.0.0")
        path = "/api/v1/device/gateways"
        self.assertEqual(pc.call("POST", path, {"gateway": str(other.pk)}).json()["error"], "offline")
        self.sync(other, token)
        self.assertEqual({g["name"]: g["online"] for g in pc.call("GET", path).json()}, {"Frankfurt": True, "Paris": True})
        self.assertEqual(pc.call("POST", path, {"gateway": str(other.pk)}).json()["tunnel"]["gateway_name"], "Paris")
        self.assertEqual(pc.call("POST", path, {"gateway": str(uuid.uuid4())}).status_code, 404)

    # ---- People -----------------------------------------------------------------------------------------------------

    def person(self, role):
        u = User.objects.create_user(role.lower(), password="a long pass phrase", is_staff=True)
        u.groups.add(Group.objects.get(name=role))
        return {"Authorization": f"Bearer {services.new_app_token(u, 'app', u)[1]}"}, u

    def test_roles(self):
        pc = self.pc(approve=False)
        view, change = self.person("Viewer")[0], self.person("Operator")[0]
        path, post = f"/api/v1/manage/devices/{pc.id}", lambda p, d, h: self.client.post(p, d, content_type="application/json", headers=h)
        self.assertEqual(self.client.get("/api/v1/manage", headers=view).json()["devices"][0]["status"], "pending")
        self.assertEqual(post(path, {"action": "approve"}, view).status_code, 403)
        self.assertEqual(post(path, {"action": "approve"}, change).json()["status"], "active")
        self.assertEqual(post("/api/v1/manage/codes", {"account": self.account.pk}, view).status_code, 403)
        self.assertRegex(post("/api/v1/manage/codes", {"account": self.account.pk}, change).json()["code"], r"^\w{4}-\w{4}-\w{4}$")
        self.assertEqual(self.client.get("/api/v1/manage").status_code, 401)
        self.assertEqual(self.client.get("/api/v1/manage", headers={"Authorization": f"Bearer {self.token}"}).status_code, 401)
        self.assertIn("device.approve", [e["action"] for e in self.client.get("/api/v1/manage/events", headers=view).json()])

    def test_creating_needs_the_right_to_create(self):
        u = User.objects.create_user("narrow", password="a long pass phrase", is_staff=True)
        h = {"Authorization": f"Bearer {services.new_app_token(u, 'app', u)[1]}"}
        post = lambda p, d: self.client.post(f"/api/v1/manage/{p}", d, content_type="application/json", headers=h).status_code
        give = lambda *names: u.user_permissions.set(Permission.objects.filter(content_type__app_label="fleet", codename__in=names))
        give("change_device", "change_policy")
        self.assertEqual(post("codes", {"account": self.account.pk}), 403)
        self.assertEqual(post("policies", {"name": "x"}), 403)
        give("add_enrollmentcode")
        self.assertEqual(post("codes", {"account": self.account.pk}), 201)
        self.assertEqual(post("codes", {"account": self.account.pk, "approve": True}), 403)
        give("add_enrollmentcode", "change_device")
        self.assertEqual(post("codes", {"account": self.account.pk, "approve": True}), 201)

    def test_a_token_ends_with_its_user_or_its_date(self):
        h, u = self.person("Viewer")
        u.is_active = False
        u.save()
        self.assertEqual(self.client.get("/api/v1/manage", headers=h).status_code, 401)

    def test_policies_are_checked(self):
        h = self.person("Operator")[0]
        post = lambda d, p="": self.client.post(f"/api/v1/manage/policies{p}", d, content_type="application/json", headers=h)
        self.assertEqual(post({"name": "x", "down_mbit": -1}).status_code, 400)
        self.assertEqual(post({"name": "x", "period": "month", "reset_day": 31}).status_code, 400)
        self.assertEqual(post({"name": "x", "period": "week", "reset_day": 9}).status_code, 400)
        made = post({"name": "Slow", "down_mbit": 2})
        self.assertEqual(made.status_code, 201)
        self.assertEqual(post({"up_mbit": 1}, f"/{made.json()['id']}").json()["down_mbit"], 2)

    def test_every_admin_page_opens(self):
        pc = self.pc()
        self.sync(batches=[self.usage(pc, 5_000_000, 1)])
        self.client.force_login(self.owner)
        for lang in ("en", "ar"):
            for m in ("user", "policy", "account", "gateway", "device", "enrollmentcode", "usage", "event", "apitoken"):
                r = self.client.get(f"/fleet/{m}/", headers={"Accept-Language": lang})
                self.assertEqual(r.status_code, 200, m)
        self.assertContains(r, 'dir="rtl"')
        self.assertEqual(self.client.get(f"/fleet/device/{pc.id}/change/").status_code, 200)
        r = self.client.post("/fleet/enrollmentcode/add/", {"account": self.account.pk}, follow=True)
        self.assertContains(r, "shown only once")
        r = self.client.post("/fleet/apitoken/add/", {"name": "app", "days": 30}, follow=True)
        self.assertContains(r, "shown only once")
        self.assertEqual(self.client.post("/fleet/event/add/").status_code, 403)

    def test_wrong_passwords_close_the_door(self):
        for _ in range(10):
            self.client.post("/login/", {"username": "owner", "password": "wrong"})
        r = self.client.post("/login/", {"username": "owner", "password": "a long pass phrase"})
        self.assertContains(r, "Too many attempts")
        self.assertTrue(Event.objects.filter(action="login.locked").exists())
        with override_settings(REST_FRAMEWORK=settings.REST_FRAMEWORK | {"NUM_PROXIES": 1}):  # The owner, from another address.
            r = self.client.post("/login/", {"username": "owner", "password": "a long pass phrase"}, headers={"X-Forwarded-For": "203.0.113.9"})
        self.assertEqual(r.status_code, 302)

    def test_guessing_codes_is_slowed_down(self):
        codes = [Pc(self.client).enroll("AAAA-AAAA-AAAA").status_code for _ in range(12)]
        self.assertEqual((codes[0], codes[-1]), (403, 429))

    def test_no_secret_is_stored(self):
        code, h = self.code(), self.person("Viewer")[0]["Authorization"].split()[1]
        with connection.cursor() as c:
            for table in connection.introspection.table_names():
                c.execute(f'select t::text from "{table}" t')
                text = " ".join(r[0] for r in c.fetchall())
                for secret in (code.replace("-", ""), h, self.token):
                    self.assertNotIn(secret, text, table)

    def test_events_cannot_be_changed(self):
        with self.assertRaises(RuntimeError):
            Event.objects.first().save()

    def test_every_text_is_translated(self):
        known, missing = gettext.translation("django", settings.BASE_DIR / "locale", ["ar"])._catalog, []
        for f in [*settings.BASE_DIR.glob("fleet/*.py"), *settings.BASE_DIR.glob("panel/*.py")]:
            for n in ast.walk(ast.parse(f.read_text("utf-8"))):
                if isinstance(n, ast.Call) and getattr(n.func, "id", "") == "_" and not known.get(n.args[0].value):
                    missing.append(n.args[0].value)
        self.assertEqual(missing, [])
        self.assertEqual(self.client.get("/api/v1/device", headers={"X-Nexus-Device": str(uuid.uuid4()), "Accept-Language": "ar"}).json()["message"], "هذا الجهاز غير معروف.")

    def test_errors_have_one_form(self):
        r = self.sync(batches=[{"seq": 0, "usage": []}])
        self.assertEqual((r.status_code, r.json()["error"]), (400, "invalid"))
        self.assertEqual(self.client.get("/health").json(), {"ok": True})


@override_settings(SECURE_SSL_REDIRECT=False)
class RaceTests(Setup, TransactionTestCase):
    """Two at the same time, each with its own database connection."""

    def setUp(self):
        self.make()

    def together(self, *jobs):
        results, gate = [None] * len(jobs), threading.Barrier(len(jobs))

        def run(i, job):
            try:
                gate.wait()
                results[i] = job()
            except Exception as e:  # noqa: BLE001
                results[i] = e
            finally:
                connection.close()
        threads = [threading.Thread(target=run, args=x) for x in enumerate(jobs)]
        for t in threads:
            t.start()
        for t in threads:
            t.join()
        return results

    def enroll(self, code):
        pc = Pc(None)
        return lambda: services.enroll(code, "PC", pc.public, pc.wg)

    def test_one_code_never_admits_two(self):
        code = self.code(approve=True)
        done = self.together(*[self.enroll(code) for _ in range(6)])
        self.assertEqual(sum(isinstance(r, Device) for r in done), 1, done)

    def test_addresses_and_the_limit_hold(self):
        done = self.together(*[self.enroll(self.code(approve=True)) for _ in range(6)])
        self.assertEqual(sum(isinstance(r, Device) for r in done), 3, done)
        self.assertEqual(sorted(Device.objects.values_list("host", flat=True)), [2, 3, 4])

    def test_reports_and_new_devices_do_not_block_each_other(self):
        d = self.enroll(self.code(approve=True))()
        Account.objects.update(max_devices=200)
        Policy.objects.update(quota_bytes=1_000_000_000)

        def report():
            for i in range(1, 41):
                services.gateway_sync(self.gateway, public_key=self.gateway.test_key, epoch="a" * 32, batches=[{"seq": i, "usage": [{"id": d.pk, "day": timezone.now().date(), "down": 100, "up": 0}]}], health={}, handshakes={d.pk: 1})

        def admit():
            for _x in range(20):
                services.suspend(d, "test")
                services.approve(d, "test")
                services.revoke(self.enroll(services.new_code(self.account, None, approve=True)[1])(), "test")
        self.assertEqual(self.together(report, admit), [None, None])
        self.assertEqual(Usage.objects.get().down, 4000)

    def test_the_same_report_at_the_same_time_counts_once(self):
        d = self.enroll(self.code(approve=True))()
        send = lambda: services.gateway_sync(self.gateway, public_key=self.gateway.test_key, epoch="a" * 32, batches=[{"seq": 1, "usage": [{"id": d.pk, "day": timezone.now().date(), "down": 100, "up": 0}]}], health={}, handshakes={})
        self.assertEqual(self.together(*[send] * 5), [1] * 5)
        self.assertEqual(Usage.objects.get().down, 100)
