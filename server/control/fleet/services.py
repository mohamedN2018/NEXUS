"""All rules of the panel. Views, the admin pages and commands only call these functions."""
import datetime as dt
import re
import secrets
from dataclasses import dataclass

from django.conf import settings
from django.db import IntegrityError, transaction
from django.db.models import Count, F, Q, Sum
from django.utils import timezone
from django.utils.crypto import salted_hmac
from django.utils.translation import gettext_lazy as _

from .models import NAME, WG_KEY, Account, ApiToken, Device, EnrollmentCode, Event, Gateway, Policy, Usage

ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"  # Without I, L, O and U, which are easily misread.
HOSTS = range(2, 255)


class Refused(Exception):
    """A request that is understood but not allowed. The code is stable, the text is for people."""

    def __init__(self, code, message, status=400):
        super().__init__(str(message))
        self.code, self.message, self.status = code, message, status


def digest(kind, secret):
    return salted_hmac(f"nexus.{kind}", secret, algorithm="sha256").hexdigest()


def record(actor, action, target="", detail="", level=Event.Level.INFO):
    Event.objects.create(actor=str(actor)[:170], action=action[:60], target=str(target)[:170], detail=str(detail)[:500], level=level)


# ---- Secrets that are shown once ------------------------------------------------------------------------------------

def new_code(account, user, *, hours=24, approve=False):
    raw = "".join(secrets.choice(ALPHABET) for _x in range(12))
    code = EnrollmentCode.objects.create(account=account, code_hash=digest("code", raw), approve=approve, expires=timezone.now() + dt.timedelta(hours=max(1, min(hours, 24 * 7))), created_by=user if getattr(user, "pk", None) else None)
    record(user, "code.create", account, f"valid until {code.expires:%Y-%m-%d %H:%M} UTC")
    return code, "-".join(raw[i:i + 4] for i in (0, 4, 8))


def new_gateway_token(gateway, actor):
    token = secrets.token_urlsafe(32)
    gateway.token_hash = digest("gateway", token)
    gateway.save(update_fields=["token_hash"])
    record(actor, "gateway.token", gateway)
    return token


def new_app_token(user, name, actor, *, days=90):
    token = secrets.token_urlsafe(32)
    item = ApiToken.objects.create(user=user, name=name, token_hash=digest("app", token), expires=timezone.now() + dt.timedelta(days=max(1, min(days, 365))))
    record(actor, "token.create", f"{user}: {name}")
    return item, token


# ---- Life of a device -----------------------------------------------------------------------------------------------

@transaction.atomic
def enroll(code, name, signing_key, wg_key, version=""):
    raw = re.sub(r"[\s-]", "", code).upper().replace("O", "0").replace("I", "1").replace("L", "1")
    item = EnrollmentCode.objects.select_for_update(of=("self",)).select_related("account").filter(code_hash=digest("code", raw)).first()
    if item is None or item.used or item.expires <= timezone.now():
        raise Refused("code", _("This code is wrong, used already, or no longer valid."), 403)
    check(NAME, name)
    check(WG_KEY, wg_key)
    account = Account.objects.select_for_update(no_key=True).get(pk=item.account_id)  # Two devices at once must not pass the limit.
    if account.devices.exclude(status=Device.Status.REVOKED).count() >= account.max_devices:
        raise Refused("devices", _("This account has no room for another device."), 403)
    try:
        with transaction.atomic():
            device = Device.objects.create(account=account, name=name, signing_key=signing_key, wg_public_key=wg_key, app_version=version[:40], last_seen=timezone.now())
    except IntegrityError:
        raise Refused("key", _("These keys belong to a device already. Create new ones."), 409) from None
    item.used, item.device = timezone.now(), device
    item.save(update_fields=["used", "device"])
    record(f"device {device.name}", "device.enroll", device, account)
    if item.approve:
        approve(device, item.created_by or "enrolment code")
    return device


def check(validator, value):
    from django.core.exceptions import ValidationError
    try:
        validator(value)
    except ValidationError as e:
        raise Refused("invalid", e.messages[0]) from None


def locked(device):
    """Locks are taken in this order: device or account, then gateway. "no_key" lets usage be written meanwhile."""
    return Device.objects.select_for_update(of=("self",), no_key=True).select_related("account__policy", "policy", "gateway").get(pk=device.pk)


@transaction.atomic
def approve(device, actor):
    """Approves a new device, or ends its suspension."""
    d = locked(device)
    if d.status == Device.Status.REVOKED:
        raise Refused("revoked", _("A revoked device cannot come back. Enrol it again."), 409)
    if d.status != Device.Status.ACTIVE:
        before, d.status = d.status, Device.Status.ACTIVE
        d.save(update_fields=["status"])
        record(actor, "device.approve" if before == Device.Status.PENDING else "device.resume", d)
    if d.gateway_id is None:
        place(d)
    return d


@transaction.atomic
def suspend(device, actor):
    d = locked(device)
    if d.status != Device.Status.ACTIVE:
        raise Refused("status", _("Only an active device can be suspended."), 409)
    d.status = Device.Status.SUSPENDED
    d.save(update_fields=["status"])
    record(actor, "device.suspend", d, level=Event.Level.WARNING)
    return d


@transaction.atomic
def revoke(device, actor):
    d = locked(device)
    if d.status != Device.Status.REVOKED:
        d.status, d.gateway, d.host = Device.Status.REVOKED, None, None
        d.save(update_fields=["status", "gateway", "host"])
        record(actor, "device.revoke", d, level=Event.Level.WARNING)
    return d


@transaction.atomic
def rotate(device, wg_key):
    check(WG_KEY, wg_key)
    d = locked(device)
    if d.status == Device.Status.REVOKED:
        raise Refused("revoked", _("This device was revoked."), 403)
    d.wg_public_key = wg_key
    try:
        with transaction.atomic():
            d.save(update_fields=["wg_public_key"])
    except IntegrityError:
        raise Refused("key", _("These keys belong to a device already. Create new ones."), 409) from None
    record(f"device {d.name}", "device.rotate", d)
    return d


# ---- Gateways -------------------------------------------------------------------------------------------------------

def assign(device, gateway):
    """The caller holds the lock on the device. The gateway is locked here, so that an address is given out once."""
    g = Gateway.objects.select_for_update(no_key=True).get(pk=gateway.pk)
    taken = set(Device.objects.filter(gateway=g).exclude(pk=device.pk).values_list("host", flat=True))
    host = next((h for h in HOSTS if h not in taken), None)
    if host is None:
        raise Refused("full", _("This gateway has no free address."), 409)
    device.gateway, device.host = g, host
    device.save(update_fields=["gateway", "host"])


def candidates():
    """Gateways that work now, the emptiest first. Nearness is not assumed to be better: devices measure that themselves."""
    # Every device that has an address counts, whatever its status.
    return sorted((g for g in Gateway.objects.annotate(load=Count("devices")) if g.online), key=lambda g: (g.load, g.name))


def place(device, *, away_from=None):
    """Finds a working gateway. Returns False when there is none; then the device keeps what it has."""
    for g in candidates():
        # After a pause of the panel itself every gateway looks silent for a moment. Only one that reported all the time while
        # the other did not proves that the other has failed.
        if g.pk != away_from and (away_from is None or g.steady):
            try:
                assign(device, g)
            except Refused:
                continue
            return True
    return False


@transaction.atomic
def choose(device, gateway_id, actor):
    d = locked(device)
    if d.status != Device.Status.ACTIVE:
        raise Refused("status", _("This device is not active."), 403)
    g = Gateway.objects.filter(pk=gateway_id, enabled=True).first()
    if g is None:
        raise Refused("gateway", _("This gateway does not exist."), 404)
    if g.pk != d.gateway_id:
        if not g.online:
            raise Refused("offline", _("This gateway is not reachable now."), 409)
        assign(d, g)
        record(actor, "device.gateway", d, g)
    return d


@transaction.atomic
def ensure_gateway(device):
    """Gives an active device a gateway, or moves it when its own has been silent for too long."""
    d = locked(device)
    if d.status == Device.Status.ACTIVE and (d.gateway is None or not d.gateway.online):
        old = d.gateway
        if place(d, away_from=old.pk if old else None) and old:
            record("panel", "device.failover", d, f"{old} → {d.gateway}", Event.Level.WARNING)
    return d


# ---- Allowances -----------------------------------------------------------------------------------------------------

def period_start(policy, today):
    if policy.period == Policy.Period.DAY:
        return today
    if policy.period == Policy.Period.WEEK:
        return today - dt.timedelta(days=(today.isoweekday() % 7 - policy.reset_day) % 7)
    if today.day >= policy.reset_day:
        return today.replace(day=policy.reset_day)
    return (today.replace(day=1) - dt.timedelta(days=1)).replace(day=policy.reset_day)


def period_end(policy, start):
    if policy.period == Policy.Period.DAY:
        return start + dt.timedelta(days=1)
    if policy.period == Policy.Period.WEEK:
        return start + dt.timedelta(days=7)
    return (start.replace(day=1) + dt.timedelta(days=32)).replace(day=policy.reset_day)


@dataclass(frozen=True)
class Allowance:
    start: dt.date
    end: dt.date
    used: int
    limit: int | None
    action: str

    @property
    def left(self):
        return None if self.limit is None else max(0, self.limit - self.used)

    @property
    def used_up(self):
        return self.limit is not None and self.used >= self.limit


def allowance(account, today=None):
    p = account.policy
    start = period_start(p, today or timezone.now().date())
    total = account.usage.filter(day__gte=start).aggregate(n=Sum(F("down") + F("up")))["n"] or 0
    return Allowance(start, period_end(p, start), total, p.quota_bytes, p.action)


def speeds(device, state):
    own = device.policy or device.account.policy
    down, up = own.down_mbit, own.up_mbit
    if state.used_up and state.action == Policy.Action.SLOW:
        slow = device.account.policy.slow_mbit
        down, up = min(down or slow, slow), min(up or slow, slow)
    return down, up


# ---- Exchange with a gateway ----------------------------------------------------------------------------------------

def gateway_orders(gateway):
    """Everything a gateway needs, also to go on alone when the panel cannot be reached. One that is switched off serves nobody."""
    devices, groups, states = [], {}, {}
    for d in () if not gateway.enabled else gateway.devices.filter(status=Device.Status.ACTIVE).select_related("account__policy", "policy").order_by("host"):
        state = states.get(d.account_id)
        if state is None:
            state = states[d.account_id] = allowance(d.account)
            slow = d.account.policy.slow_mbit if state.action == Policy.Action.SLOW else None
            if state.limit is not None and state.action != Policy.Action.NOTIFY:
                groups[str(d.account_id)] = {"left": state.left, "limit": state.limit, "slow_mbit": slow, "start": state.start.isoformat(), "until": state.end.isoformat(),
                                                "period": d.account.policy.period, "reset_day": d.account.policy.reset_day}
        down, up = (d.policy or d.account.policy).down_mbit, (d.policy or d.account.policy).up_mbit
        devices.append({"id": str(d.pk), "key": d.wg_public_key, "host": d.host, "down_mbit": down, "up_mbit": up, "group": str(d.account_id)})
    return {"subnet": f"{gateway.subnet}/24", "devices": devices, "groups": groups}


def gateway_sync(gateway, *, public_key, epoch, batches, health, handshakes, subnet=None):
    """Counts usage reports exactly once and returns the number up to which the gateway may forget them."""
    check(WG_KEY, public_key)
    if subnet is not None and subnet != f"{gateway.subnet}/24":
        # It would refuse every order, so it must not count as working.
        raise Refused("subnet", f"The gateway uses {subnet}, the panel expects {gateway.subnet}/24.", 409)
    done, touched = count(gateway, public_key, epoch, batches, health)
    # Outside of the transaction above: it holds the gateway, and enrolling locks an account first and a gateway second.
    now = timezone.now()
    for d_id, seconds in handshakes.items():
        Device.objects.filter(pk=d_id, gateway=gateway).update(last_handshake=now - dt.timedelta(seconds=seconds))
    for pk in touched:
        report_used_up(pk)
    return done


@transaction.atomic
def count(gateway, public_key, epoch, batches, health):
    g = Gateway.objects.select_for_update(no_key=True).get(pk=gateway.pk)
    if g.public_key != public_key:
        record(f"gateway {g.name}", "gateway.key", g, "first contact" if not g.public_key else "the key has changed", Event.Level.WARNING if g.public_key else Event.Level.INFO)
    if g.epoch != epoch:
        g.epoch, g.sequence = epoch, 0
    touched = set()
    for b in sorted(batches, key=lambda b: b["seq"]):
        if b["seq"] <= g.sequence:
            continue  # Its answer was lost on the way. It has been counted.
        for u in b["usage"]:
            # A device may have moved to another gateway or been revoked since. Its bytes still count.
            d = Device.objects.filter(pk=u["id"]).first()
            if d is None:
                continue
            row, _new = Usage.objects.get_or_create(device=d, day=u["day"], defaults={"account_id": d.account_id})
            Usage.objects.filter(pk=row.pk).update(down=F("down") + u["down"], up=F("up") + u["up"])
            touched.add(d.account_id)
        g.sequence = b["seq"]
    now = timezone.now()
    if g.last_seen is None or (now - g.last_seen).total_seconds() >= settings.GATEWAY_OFFLINE_AFTER:
        g.contact_since = now
    g.public_key, g.health, g.last_seen = public_key, health, now
    g.save(update_fields=["public_key", "epoch", "sequence", "health", "last_seen", "contact_since"])
    return g.sequence, touched


@transaction.atomic
def report_used_up(account_id):
    """Once for each period."""
    account = Account.objects.select_for_update(of=("self",), no_key=True).select_related("policy").get(pk=account_id)
    state = allowance(account)
    if state.used_up and account.used_up_since != state.start:
        account.used_up_since = state.start
        account.save(update_fields=["used_up_since"])
        record("panel", "allowance.used_up", account, f"{state.used} of {state.limit} bytes, {state.action}", Event.Level.WARNING)
