"""HTTP API, version 1. See docs/API_REFERENCE.md. Views check the form of a request, services decide."""
import logging

import redis
from django.conf import settings
from django.db import connection
from django.db.models import Sum
from django.http import JsonResponse
from django.shortcuts import get_object_or_404
from django.utils import timezone
from django.utils.translation import gettext_lazy as _
from rest_framework import serializers as s
from rest_framework.exceptions import APIException, PermissionDenied
from rest_framework.response import Response
from rest_framework.views import APIView, exception_handler

from . import services
from .auth import AppTokenAuth, DeviceAuth, GatewayAuth, HasRole, IsDevice, IsGateway, load_key, throttle
from .models import Account, Device, Event, Gateway, Policy, Usage
from .services import Refused

log = logging.getLogger("nexus")


def on_error(e, context):
    """One form for every error: {"error": stable code, "message": text}."""
    if isinstance(e, Refused):
        return Response({"error": e.code, "message": str(e.message)}, status=e.status)
    if isinstance(e, redis.RedisError):
        # Without Redis neither replays nor floods can be recognised, so signed requests wait.
        log.error("Redis is not available: %s", e)
        return Response({"error": "busy", "message": str(_("The service is not available for a moment. Try again."))}, status=503, headers={"Retry-After": "30"})
    r = exception_handler(e, context)
    if r is not None and isinstance(e, APIException):
        codes = e.get_codes()
        plain = isinstance(codes, str)
        r.data = {"error": codes if plain else "invalid", "message": str(e.detail) if plain else str(_("The request is not valid."))} | ({} if plain else {"fields": e.detail})
    return r


def valid(serializer, request):
    x = serializer(data=request.data)
    x.is_valid(raise_exception=True)
    return x.validated_data


def health(request):
    try:
        with connection.cursor() as c:
            c.execute("select 1")
    except Exception:  # noqa: BLE001 - whatever is wrong, the answer is the same.
        return JsonResponse({"ok": False}, status=503)
    return JsonResponse({"ok": True})


# ---- Devices --------------------------------------------------------------------------------------------------------

class EnrollForm(s.Serializer):
    code = s.CharField(max_length=40)
    name = s.CharField(max_length=80)
    signing_key = s.CharField(max_length=200)
    wg_public_key = s.CharField(max_length=44)
    version = s.CharField(max_length=40, required=False, allow_blank=True)


def limit_size(get_response):
    """Django limits forms, but not the JSON that REST framework reads. Without this, a few huge requests fill the memory."""
    def middleware(request):
        size = request.META.get("CONTENT_LENGTH") or "0"
        if not size.isascii() or not size.isdigit() or int(size[:12]) > settings.DATA_UPLOAD_MAX_MEMORY_SIZE:
            return JsonResponse({"error": "size", "message": "The request is too large."}, status=413)
        return get_response(request)
    return middleware


def device_state(d):
    a = services.allowance(d.account)
    down, up = services.speeds(d, a)
    tunnel = None
    if d.status == Device.Status.ACTIVE and d.gateway and d.gateway.public_key:
        tunnel = {"gateway": str(d.gateway_id), "gateway_name": d.gateway.name, "endpoint": d.gateway.endpoint, "public_key": d.gateway.public_key, "addresses": [f"{d.address}/32", f"fd86:6e78::{d.host:x}/128"], "dns": d.gateway.dns, "mtu": 1420, "online": d.gateway.online}
    return {
        "id": str(d.pk), "name": d.name, "status": d.status, "account": d.account.name, "wg_public_key": d.wg_public_key, "down_mbit": down, "up_mbit": up,
        "allowance": {"used": a.used, "limit": a.limit, "action": a.action, "used_up": a.used_up, "start": a.start, "end": a.end}, "tunnel": tunnel,
    }


class Enroll(APIView):
    authentication_classes, permission_classes = [], []
    throttle_classes = throttle("enroll")

    def post(self, request):
        x = valid(EnrollForm, request)
        load_key(x["signing_key"])
        d = services.enroll(x["code"], x["name"], x["signing_key"], x["wg_public_key"], x.get("version", ""))
        return Response(device_state(services.ensure_gateway(d)), status=201)


class DeviceView(APIView):
    authentication_classes, permission_classes = [DeviceAuth], [IsDevice]
    throttle_classes = throttle("device")


class DeviceMe(DeviceView):
    def get(self, request):
        d = services.ensure_gateway(request.user.item)
        version = request.headers.get("X-Nexus-Version", "")[:40]
        Device.objects.filter(pk=d.pk).update(last_seen=timezone.now(), **({"app_version": version} if version else {}))
        return Response(device_state(d))

    def delete(self, request):
        """The user of the device removes it. Its keys never work again."""
        d = services.revoke(request.user.item, f"device {request.user.item.name}")
        return Response({"id": str(d.pk), "status": d.status})


class KeyForm(s.Serializer):
    wg_public_key = s.CharField(max_length=44)


class DeviceKey(DeviceView):
    def post(self, request):
        return Response(device_state(services.rotate(request.user.item, valid(KeyForm, request)["wg_public_key"])))


class ChooseForm(s.Serializer):
    gateway = s.UUIDField()


class DeviceGateway(DeviceView):
    def get(self, request):
        return Response([{"id": str(g.pk), "name": g.name, "region": g.region, "endpoint": g.endpoint, "online": g.online, "devices": g.health.get("devices"), "line_use": g.health.get("line_use")} for g in Gateway.objects.filter(enabled=True)])

    def post(self, request):
        d = request.user.item
        return Response(device_state(services.choose(d, valid(ChooseForm, request)["gateway"], f"device {d.name}")))


# ---- Gateways -------------------------------------------------------------------------------------------------------

class UsageForm(s.Serializer):
    id = s.UUIDField()
    day = s.DateField()
    down = s.IntegerField(min_value=0, max_value=1 << 50)
    up = s.IntegerField(min_value=0, max_value=1 << 50)


class BatchForm(s.Serializer):
    seq = s.IntegerField(min_value=1, max_value=1 << 62)
    usage = UsageForm(many=True, max_length=2000)


class HealthForm(s.Serializer):
    devices = s.IntegerField(min_value=0, required=False)
    connected = s.IntegerField(min_value=0, required=False)
    down_mbit = s.FloatField(min_value=0, required=False)
    up_mbit = s.FloatField(min_value=0, required=False)
    total_mbit = s.FloatField(min_value=0, required=False)
    line_use = s.FloatField(min_value=0, required=False)
    uptime = s.IntegerField(min_value=0, required=False)
    version = s.CharField(max_length=20, required=False)


class SyncForm(s.Serializer):
    public_key = s.CharField(max_length=44)
    epoch = s.RegexField(r"^[0-9a-f]{32}$")
    subnet = s.CharField(max_length=20, required=False)
    batches = BatchForm(many=True, max_length=50)
    handshakes = s.DictField(child=s.IntegerField(min_value=0, max_value=1 << 31), required=False)
    health = HealthForm(required=False)

    def validate_handshakes(self, value):
        field = s.UUIDField()
        return {field.to_internal_value(k): v for k, v in value.items()}


class GatewaySync(APIView):
    authentication_classes, permission_classes = [GatewayAuth], [IsGateway]

    def post(self, request):
        x = valid(SyncForm, request)
        g = request.user.item
        done = services.gateway_sync(g, public_key=x["public_key"], epoch=x["epoch"], batches=x["batches"], health=dict(x.get("health", {})), subnet=x.get("subnet"), handshakes=x.get("handshakes", {}))
        return Response({"accepted": done, **services.gateway_orders(g)})


# ---- Management -----------------------------------------------------------------------------------------------------

class ManageView(APIView):
    authentication_classes, permission_classes = [AppTokenAuth], [HasRole]
    throttle_classes = throttle("manage")
    model = "device"

    def creates(self):
        """Whether a POST makes something new."""
        return False


class PolicyForm(s.ModelSerializer):
    class Meta:
        model = Policy
        fields = ["id", "name", "down_mbit", "up_mbit", "quota_bytes", "period", "reset_day", "action", "slow_mbit"]

    def validate(self, attrs):
        from django.core.exceptions import ValidationError
        try:
            Policy(**({f: getattr(self.instance, f) for f in self.Meta.fields} if self.instance else {}) | attrs).clean()
        except ValidationError as e:
            raise s.ValidationError(e.message_dict) from None
        return attrs


class ManageOverview(ManageView):
    def get(self, request):
        devices = Device.objects.select_related("account__policy", "policy", "gateway").exclude(status=Device.Status.REVOKED)
        start = timezone.now().date().replace(day=1)
        used = {r["device"]: r for r in Usage.objects.filter(day__gte=start).values("device").annotate(d=Sum("down"), u=Sum("up"))}
        return Response({
            "role": "change" if request.user.has_perm("fleet.change_device") else "view",
            "devices": [{"id": str(d.pk), "name": d.name, "account": d.account_id, "account_name": d.account.name, "status": d.status, "policy": d.policy_id, "gateway": d.gateway.name if d.gateway else None, "address": d.address, "version": d.app_version,
                         "last_seen": d.last_seen, "last_handshake": d.last_handshake, "month_down": (r := used.get(d.pk, {})).get("d", 0), "month_up": r.get("u", 0)} for d in devices],
            "accounts": [{"id": a.pk, "name": a.name, "policy": a.policy_id, "max_devices": a.max_devices, "used": (x := services.allowance(a)).used, "limit": x.limit, "used_up": x.used_up, "end": x.end} for a in Account.objects.select_related("policy")],
            "policies": PolicyForm(Policy.objects.all(), many=True).data,
            "gateways": [{"id": str(g.pk), "name": g.name, "region": g.region, "endpoint": g.endpoint, "enabled": g.enabled, "online": g.online, "last_seen": g.last_seen, "health": g.health} for g in Gateway.objects.all()],
        })


class ManageEvents(ManageView):
    model = "event"

    def get(self, request):
        return Response([{"at": e.at, "level": e.level, "actor": e.actor, "action": e.action, "target": e.target, "detail": e.detail} for e in Event.objects.all()[:200]])


class ActionForm(s.Serializer):
    action = s.ChoiceField(["approve", "suspend", "revoke", "policy", "rename"])
    policy = s.PrimaryKeyRelatedField(queryset=Policy.objects.all(), allow_null=True, required=False)
    name = s.CharField(max_length=80, required=False)


class ManageDevice(ManageView):
    def post(self, request, pk):
        d, x, who = get_object_or_404(Device, pk=pk), valid(ActionForm, request), request.user
        if x["action"] == "policy":
            if "policy" not in x:
                raise s.ValidationError({"policy": [_("This field is required.")]})
            d.policy = x["policy"]
            d.save(update_fields=["policy"])
            services.record(who, "device.policy", d, d.policy or d.account.policy)
        elif x["action"] == "rename":
            services.check(services.NAME, x.get("name", ""))
            services.record(who, "device.rename", d, x["name"])
            d.name = x["name"]
            d.save(update_fields=["name"])
        else:
            getattr(services, x["action"])(d, who)
        return Response(device_state(Device.objects.select_related("account__policy", "policy", "gateway").get(pk=pk)))


class ManagePolicy(ManageView):
    model = "policy"

    def creates(self):
        return "pk" not in self.kwargs

    def post(self, request, pk=None):
        form = PolicyForm(get_object_or_404(Policy, pk=pk) if pk else None, data=request.data, partial=bool(pk))
        form.is_valid(raise_exception=True)
        p = form.save()
        services.record(request.user, "policy.save", p, f"{p.down_mbit}/{p.up_mbit} Mbit/s, {p.quota_bytes} bytes per {p.period}, {p.action}")
        return Response(PolicyForm(p).data, status=200 if pk else 201)


class CodeForm(s.Serializer):
    account = s.PrimaryKeyRelatedField(queryset=Account.objects.all())
    hours = s.IntegerField(min_value=1, max_value=168, default=24)
    approve = s.BooleanField(default=False)


class ManageCode(ManageView):
    model = "enrollmentcode"

    def creates(self):
        return True

    def post(self, request):
        x = valid(CodeForm, request)
        # Such a code lets a device in without a second look, so it needs the right to approve devices as well.
        if x["approve"] and not request.user.has_perm("fleet.change_device"):
            raise PermissionDenied()
        item, text = services.new_code(x["account"], request.user, hours=x["hours"], approve=x["approve"])
        return Response({"code": text, "expires": item.expires}, status=201)
