"""
Who is asking? A device signs every request with the key that never leaves it. A gateway and the app of an
administrator show a long random token. People sign in to the admin pages with a password.
"""
import base64
import hashlib
import time

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.serialization import load_der_public_key
from django.contrib.admin.forms import AdminAuthenticationForm
from django.core.cache import cache
from django.core.exceptions import ValidationError
from django.utils import timezone
from django.utils.translation import gettext_lazy as _
from rest_framework.authentication import BaseAuthentication
from rest_framework.exceptions import AuthenticationFailed
from rest_framework.permissions import BasePermission
from rest_framework.throttling import BaseThrottle, SimpleRateThrottle

from .models import ApiToken, Device, Gateway
from .services import Refused, digest, record

SKEW = 300


def load_key(text):
    """Accepts a P-256 public key in the form that Windows exports (SubjectPublicKeyInfo, Base64)."""
    try:
        key = load_der_public_key(base64.b64decode(text, validate=True))
    except (ValueError, TypeError):
        key = None
    if not isinstance(key, ec.EllipticCurvePublicKey) or not isinstance(key.curve, ec.SECP256R1):
        raise Refused("invalid", _("The device key is not valid."))
    return key


def verify(key_text, method, path, stamp, nonce, body, signature):
    if len(nonce) < 16 or len(nonce) > 64 or not stamp.isascii() or not stamp.isdigit() or len(stamp) > 12:
        return False
    text = "\n".join([method, path, stamp, nonce, hashlib.sha256(body).hexdigest()]).encode()
    try:
        load_key(key_text).verify(base64.b64decode(signature, validate=True), text, ec.ECDSA(hashes.SHA256()))
        return True
    except (InvalidSignature, ValueError):
        return False


class Caller:
    """What DRF calls a user. It has no rights in Django."""
    is_authenticated, is_staff, is_superuser, pk = True, False, False, None

    def __init__(self, item):
        self.item = item


class DeviceAuth(BaseAuthentication):
    def authenticate_header(self, request):
        return "Nexus-Signature"

    def authenticate(self, request):
        h = request.headers
        ident, stamp, nonce, signature = (h.get(f"X-Nexus-{x}", "") for x in ("Device", "Time", "Nonce", "Signature"))
        if not ident:
            return None
        try:
            device = Device.objects.select_related("account__policy", "policy", "gateway").get(pk=ident)
        except (Device.DoesNotExist, ValidationError, ValueError):
            raise AuthenticationFailed(_("This device is not known."), "device") from None
        if not verify(device.signing_key, request.method, request.get_full_path(), stamp, nonce, request.body, signature):
            raise AuthenticationFailed(_("The signature of this request is not valid."), "signature")
        if abs(time.time() - int(stamp)) > SKEW:
            raise AuthenticationFailed(_("The clock of this device is wrong by more than five minutes."), "clock")
        if not cache.add(f"nonce:{device.pk}:{nonce}", 1, 2 * SKEW + 60):
            raise AuthenticationFailed(_("This request was sent before."), "replay")
        if device.status == Device.Status.REVOKED:
            raise AuthenticationFailed(_("This device was revoked."), "revoked")
        return Caller(device), None


def bearer(request):
    kind, _x, token = request.headers.get("Authorization", "").partition(" ")
    return token if kind == "Bearer" and 20 <= len(token) <= 200 else None


class GatewayAuth(BaseAuthentication):
    """Uses the database only, so that gateways keep working while Redis is away."""

    def authenticate_header(self, request):
        return "Bearer"

    def authenticate(self, request):
        if (token := bearer(request)) is None:
            return None
        gateway = Gateway.objects.filter(token_hash=digest("gateway", token)).first()
        if gateway is None:
            raise AuthenticationFailed(_("This token is not valid."), "token")
        return Caller(gateway), None


class AppTokenAuth(BaseAuthentication):
    def authenticate_header(self, request):
        return "Bearer"

    def authenticate(self, request):
        if (token := bearer(request)) is None:
            return None
        item = ApiToken.objects.select_related("user").filter(token_hash=digest("app", token), expires__gt=timezone.now()).first()
        if item is None or not item.user.is_active or not item.user.is_staff:
            raise AuthenticationFailed(_("This token is not valid."), "token")
        ApiToken.objects.filter(pk=item.pk).update(last_used=timezone.now())
        return item.user, item


def caller_is(kind):
    class Permission(BasePermission):
        def has_permission(self, request, view):
            return isinstance(getattr(request.user, "item", None), kind)
    return Permission


IsDevice, IsGateway = caller_is(Device), caller_is(Gateway)


class HasRole(BasePermission):
    """Reading needs the view right, a view that creates something the add right, everything else the change right. The same as in the admin pages."""

    def has_permission(self, request, view):
        u = request.user
        right = "view" if request.method in ("GET", "HEAD") else "add" if view.creates() else "change"
        return bool(u and u.is_authenticated and u.is_staff and u.has_perm(f"fleet.{right}_{view.model}"))


class Throttle(SimpleRateThrottle):
    def get_cache_key(self, request, view):
        item = getattr(request.user, "item", None)
        who = item.pk if item else request.user.pk if request.user and request.user.pk else self.get_ident(request)
        return f"throttle:{self.scope}:{who}"


def throttle(name):
    return [type(f"{name}Throttle", (Throttle,), {"scope": name})]


class LoginForm(AdminAuthenticationForm):
    """
    Ten wrong passwords from one address close the door for 15 minutes. The limit for a name is higher, so that it stops
    guessing from many addresses while a single stranger cannot lock the owner out.
    """
    SECONDS = 900

    def clean(self):
        name = (self.cleaned_data.get("username") or "")[:150].lower()
        address = BaseThrottle().get_ident(self.request)
        limits = {f"login:{digest('login', x)}": n for x, n in ((f"name {name}", 100), (f"address {address}", 10))}
        if any((cache.get(k) or 0) >= n for k, n in limits.items()):
            raise ValidationError(_("Too many attempts. Try again in 15 minutes."), code="locked")
        try:
            result = super().clean()
        except ValidationError:
            for k, n in limits.items():
                cache.add(k, 0, self.SECONDS)
                if cache.incr(k) == n:
                    record(name or "?", "login.locked", detail=address, level="warning")
            raise
        return result
