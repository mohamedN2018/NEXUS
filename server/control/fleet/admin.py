from django import forms
from django.contrib import admin, messages
from django.contrib.auth.admin import UserAdmin
from django.utils.translation import gettext_lazy as _

from . import services
from .models import Account, ApiToken, Device, EnrollmentCode, Event, Gateway, Policy, Usage, User


def size(n):
    for unit in ("B", "KB", "MB", "GB"):
        if n < 1000:
            return f"{n:.0f} {unit}" if unit == "B" else f"{n:.1f} {unit}"
        n /= 1000
    return f"{n:.1f} TB"


class Audited(admin.ModelAdmin):
    """Writes every change into the audit log of the panel, with the names of the changed fields."""

    def save_model(self, request, obj, form, change):
        if change:
            # Only what the person changed. The rest may be older than what a gateway or a device wrote meanwhile.
            fields = {f.name for f in obj._meta.concrete_fields}
            obj.save(update_fields=[n for n in form.changed_data if n in fields])
        else:
            super().save_model(request, obj, form, change)
        services.record(request.user, f"{obj._meta.model_name}.{'change' if change else 'create'}", obj, ", ".join(form.changed_data))

    def delete_model(self, request, obj):
        name = str(obj)
        super().delete_model(request, obj)
        services.record(request.user, f"{obj._meta.model_name}.delete", name)

    def delete_queryset(self, request, queryset):
        for x in queryset:
            self.delete_model(request, x)


class ReadOnly(admin.ModelAdmin):
    def has_add_permission(self, request, obj=None):
        return False

    has_change_permission = has_delete_permission = has_add_permission


@admin.register(User)
class PeopleAdmin(UserAdmin):
    def save_model(self, request, obj, form, change):
        super().save_model(request, obj, form, change)
        services.record(request.user, f"user.{'change' if change else 'create'}", obj, ", ".join(form.changed_data))


@admin.register(Policy)
class PolicyAdmin(Audited):
    list_display = ["name", "down_mbit", "up_mbit", "allowance", "period", "action"]

    @admin.display(description=_("data allowance (bytes)"))
    def allowance(self, p):
        return size(p.quota_bytes) if p.quota_bytes else "–"


@admin.register(Account)
class AccountAdmin(Audited):
    list_display = ["name", "policy", "used", "max_devices"]
    list_select_related = ["policy"]
    search_fields = ["name"]

    @admin.display(description=_("used in this period"))
    def used(self, a):
        x = services.allowance(a)
        return size(x.used) + (f" / {size(x.limit)}" if x.limit else "")


@admin.register(Gateway)
class GatewayAdmin(Audited):
    list_display = ["name", "region", "endpoint", "is_online", "last_seen", "enabled"]
    readonly_fields = ["public_key", "last_seen", "health"]
    actions = ["new_token"]

    def get_readonly_fields(self, request, obj=None):
        # Addresses of its devices would change under them.
        return [*self.readonly_fields, "subnet"] if obj and obj.devices.exists() else self.readonly_fields

    @admin.display(description=_("online"), boolean=True)
    def is_online(self, g):
        return g.online

    @admin.action(description=_("Create a new access token (the old one ends)"), permissions=["change"])
    def new_token(self, request, queryset):
        for g in queryset:
            messages.warning(request, _("Token for %(name)s, shown only once: %(token)s") % {"name": g, "token": services.new_gateway_token(g, request.user)})


@admin.register(Device)
class DeviceAdmin(Audited):
    list_display = ["name", "account", "status", "gateway", "address", "last_handshake", "app_version"]
    list_filter = ["status", "gateway", "account"]
    list_select_related = ["account", "gateway"]
    search_fields = ["name", "account__name", "wg_public_key"]
    fields = ["name", "account", "status", "policy", "gateway", "address", "wg_public_key", "app_version", "created", "last_seen", "last_handshake"]
    readonly_fields = ["account", "status", "gateway", "address", "wg_public_key", "app_version", "created", "last_seen", "last_handshake"]
    actions = ["approve", "suspend", "revoke"]

    def has_add_permission(self, request):
        return False  # Only a device itself has its private keys, so it has to enrol.

    def has_delete_permission(self, request, obj=None):
        return False  # Revoking keeps its usage.

    def each(self, request, queryset, action):
        for d in queryset:
            try:
                action(d, request.user)
            except services.Refused as e:
                messages.error(request, f"{d}: {e.message}")

    @admin.action(description=_("Approve, or end the suspension"), permissions=["change"])
    def approve(self, request, queryset):
        self.each(request, queryset, services.approve)

    @admin.action(description=_("Suspend"), permissions=["change"])
    def suspend(self, request, queryset):
        self.each(request, queryset, services.suspend)

    @admin.action(description=_("Revoke for ever"), permissions=["change"])
    def revoke(self, request, queryset):
        self.each(request, queryset, services.revoke)


@admin.register(EnrollmentCode)
class CodeAdmin(admin.ModelAdmin):
    list_display = ["account", "created", "expires", "approve", "device", "created_by"]
    list_select_related = ["account", "device", "created_by"]
    fields = ["account", "approve"]

    def has_change_permission(self, request, obj=None):
        return False

    def save_model(self, request, obj, form, change):
        item, text = services.new_code(obj.account, request.user, approve=obj.approve)
        vars(obj).update(vars(item))  # Django goes on with obj.
        messages.warning(request, _("Code, shown only once: %(code)s") % {"code": text})


class TokenForm(forms.ModelForm):
    days = forms.IntegerField(label=_("valid for days"), min_value=1, max_value=365, initial=90)


@admin.register(ApiToken)
class TokenAdmin(admin.ModelAdmin):
    """Everybody creates tokens for themselves only."""
    form = TokenForm
    list_display = ["name", "user", "expires", "last_used"]
    fields = ["name", "days"]

    def get_queryset(self, request):
        q = super().get_queryset(request)
        return q if request.user.is_superuser else q.filter(user=request.user)

    def has_change_permission(self, request, obj=None):
        return False

    def save_model(self, request, obj, form, change):
        item, text = services.new_app_token(request.user, obj.name, request.user, days=form.cleaned_data["days"])
        vars(obj).update(vars(item))  # Django goes on with obj.
        messages.warning(request, _("Token for %(name)s, shown only once: %(token)s") % {"name": obj, "token": text})


@admin.register(Usage)
class UsageAdmin(ReadOnly):
    list_display = ["day", "account", "device", "download", "upload"]
    list_filter = ["account"]
    list_select_related = ["account", "device"]
    date_hierarchy = "day"

    @admin.display(description=_("download"), ordering="down")
    def download(self, u):
        return size(u.down)

    @admin.display(description=_("upload"), ordering="up")
    def upload(self, u):
        return size(u.up)


@admin.register(Event)
class EventAdmin(ReadOnly):
    list_display = ["at", "level", "actor", "action", "target", "detail"]
    list_filter = ["level", "action"]
    search_fields = ["actor", "target", "detail"]
    date_hierarchy = "at"
