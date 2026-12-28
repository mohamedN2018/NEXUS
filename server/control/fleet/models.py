"""
Devices, gateways, policies and byte totals. The panel never holds a private key, and it never learns which sites or
programs a device uses. Public keys identify devices, and tokens are stored as hashes only.
"""
import uuid

from django.conf import settings
from django.contrib.auth.models import AbstractUser
from django.core.validators import MaxValueValidator, MinValueValidator, RegexValidator
from django.db import models
from django.db.models import Q
from django.utils import timezone
from django.utils.translation import gettext_lazy as _

NAME = RegexValidator(r"^[^\x00-\x1f\x7f<>]{1,80}$", _("Use 1-80 characters without control characters."))
WG_KEY = RegexValidator(r"^[A-Za-z0-9+/]{42}[AEIMQUYcgkosw048]=$", _("This is not a WireGuard public key."))
ENDPOINT = RegexValidator(r"^([A-Za-z0-9.-]{1,253}|\[[0-9A-Fa-f:]+\]):\d{1,5}$", _("Use host:port, for example vpn.example.com:51820."))
SUBNET = RegexValidator(r"^(10\.\d{1,3}\.\d{1,3}|172\.(1[6-9]|2\d|3[01])\.\d{1,3}|192\.168\.\d{1,3})\.0$", _("Use a private address that ends in .0, for example 10.86.0.0."))
SPEED = [MinValueValidator(0.1), MaxValueValidator(10000)]


class User(AbstractUser):
    """People who manage devices. Roles are the groups Viewer and Operator; owners are superusers."""


class Policy(models.Model):
    class Period(models.TextChoices):
        DAY = "day", _("Day")
        WEEK = "week", _("Week")
        MONTH = "month", _("Month")

    class Action(models.TextChoices):
        NOTIFY = "notify", _("Notify only")
        SLOW = "slow", _("Slow down")
        BLOCK = "block", _("Block")

    name = models.CharField(_("name"), max_length=80, unique=True, validators=[NAME])
    down_mbit = models.FloatField(_("download limit (Mbit/s)"), null=True, blank=True, validators=SPEED)
    up_mbit = models.FloatField(_("upload limit (Mbit/s)"), null=True, blank=True, validators=SPEED)
    quota_bytes = models.BigIntegerField(_("data allowance (bytes)"), null=True, blank=True, validators=[MinValueValidator(1_000_000)])
    period = models.CharField(_("period"), max_length=5, choices=Period, default=Period.MONTH)
    reset_day = models.PositiveSmallIntegerField(_("reset day"), default=1, validators=[MaxValueValidator(28)], help_text=_("Month: 1-28. Week: 0 is Sunday. Not used for days."))
    action = models.CharField(_("when used up"), max_length=6, choices=Action, default=Action.NOTIFY)
    slow_mbit = models.FloatField(_("speed when slowed down (Mbit/s)"), default=1, validators=SPEED)

    class Meta:
        verbose_name, verbose_name_plural = _("policy"), _("policies")
        ordering = ["name"]

    def __str__(self):
        return self.name

    def clean(self):
        from django.core.exceptions import ValidationError
        if self.period == self.Period.MONTH and not 1 <= (self.reset_day or 0) <= 28:
            raise ValidationError({"reset_day": _("Month: 1-28. Week: 0 is Sunday. Not used for days.")})
        if self.period == self.Period.WEEK and (self.reset_day or 0) > 6:
            raise ValidationError({"reset_day": _("Month: 1-28. Week: 0 is Sunday. Not used for days.")})


class Account(models.Model):
    """Owns devices. The allowance belongs to the account, so installing NEXUS again does not reset it."""
    name = models.CharField(_("name"), max_length=80, unique=True, validators=[NAME])
    policy = models.ForeignKey(Policy, models.PROTECT, verbose_name=_("policy"))
    max_devices = models.PositiveSmallIntegerField(_("most devices"), default=5, validators=[MinValueValidator(1), MaxValueValidator(250)])
    created = models.DateTimeField(_("created"), auto_now_add=True)
    used_up_since = models.DateField(null=True, editable=False)  # Start of the period in which this was reported.

    class Meta:
        verbose_name, verbose_name_plural = _("account"), _("accounts")
        ordering = ["name"]

    def __str__(self):
        return self.name


class Gateway(models.Model):
    id = models.UUIDField(primary_key=True, default=uuid.uuid4, editable=False)
    name = models.CharField(_("name"), max_length=80, unique=True, validators=[NAME])
    region = models.CharField(_("region"), max_length=80, blank=True)
    endpoint = models.CharField(_("endpoint"), max_length=270, validators=[ENDPOINT])
    subnet = models.GenericIPAddressField(_("first address of the /24"), protocol="IPv4", default="10.86.0.0", validators=[SUBNET])
    dns = models.GenericIPAddressField(_("DNS server"), default="1.1.1.1")
    enabled = models.BooleanField(_("enabled"), default=True)
    token_hash = models.CharField(max_length=64, blank=True, editable=False)
    public_key = models.CharField(_("public key"), max_length=44, blank=True, editable=False)
    last_seen = models.DateTimeField(_("last contact"), null=True, editable=False)
    contact_since = models.DateTimeField(null=True, editable=False)  # Without a longer pause until last_seen.
    health = models.JSONField(_("health"), default=dict, editable=False)
    # Numbers of the last usage report that was counted. A new epoch means that the gateway started with an empty store.
    epoch = models.CharField(max_length=32, blank=True, editable=False)
    sequence = models.BigIntegerField(default=0, editable=False)

    class Meta:
        verbose_name, verbose_name_plural = _("gateway"), _("gateways")
        ordering = ["name"]

    def __str__(self):
        return self.name

    @property
    def online(self):
        return bool(self.enabled and self.public_key and self.last_seen and (timezone.now() - self.last_seen).total_seconds() < settings.GATEWAY_OFFLINE_AFTER)

    @property
    def steady(self):
        """Online, and in contact for longer than another gateway may be silent."""
        return self.online and self.contact_since is not None and (timezone.now() - self.contact_since).total_seconds() >= settings.GATEWAY_OFFLINE_AFTER


class Device(models.Model):
    class Status(models.TextChoices):
        PENDING = "pending", _("Waiting for approval")
        ACTIVE = "active", _("Active")
        SUSPENDED = "suspended", _("Suspended")
        REVOKED = "revoked", _("Revoked")

    id = models.UUIDField(primary_key=True, default=uuid.uuid4, editable=False)
    account = models.ForeignKey(Account, models.PROTECT, related_name="devices", verbose_name=_("account"))
    name = models.CharField(_("name"), max_length=80, validators=[NAME])
    status = models.CharField(_("status"), max_length=9, choices=Status, default=Status.PENDING)
    policy = models.ForeignKey(Policy, models.PROTECT, null=True, blank=True, verbose_name=_("own speed limits"), help_text=_("Only the speeds of this policy count. The allowance always comes from the account."))
    gateway = models.ForeignKey(Gateway, models.PROTECT, null=True, blank=True, related_name="devices", verbose_name=_("gateway"))
    host = models.PositiveSmallIntegerField(_("address in the VPN"), null=True, blank=True, editable=False)
    signing_key = models.CharField(max_length=200, unique=True, editable=False)
    wg_public_key = models.CharField(_("WireGuard public key"), max_length=44, unique=True, editable=False, validators=[WG_KEY])
    app_version = models.CharField(_("NEXUS version"), max_length=40, blank=True, editable=False)
    created = models.DateTimeField(_("created"), auto_now_add=True)
    last_seen = models.DateTimeField(_("last contact"), null=True, editable=False)
    last_handshake = models.DateTimeField(_("last connection"), null=True, editable=False)

    class Meta:
        verbose_name, verbose_name_plural = _("device"), _("devices")
        ordering = ["name"]
        constraints = [
            models.UniqueConstraint(fields=["gateway", "host"], name="one_device_per_address"),
            models.CheckConstraint(condition=Q(host__isnull=True) | Q(host__gte=2, host__lte=254), name="host_in_subnet"),
        ]

    def __str__(self):
        return self.name

    @property
    def address(self):
        return f"{self.gateway.subnet.rsplit('.', 1)[0]}.{self.host}" if self.gateway and self.host else None


class EnrollmentCode(models.Model):
    """Works once and for a limited time. Only its hash is stored."""
    account = models.ForeignKey(Account, models.CASCADE, verbose_name=_("account"))
    code_hash = models.CharField(max_length=64, unique=True, editable=False)
    approve = models.BooleanField(_("approve the device at once"), default=False)
    expires = models.DateTimeField(_("valid until"))
    created_by = models.ForeignKey(User, models.SET_NULL, null=True, editable=False, verbose_name=_("created by"))
    created = models.DateTimeField(_("created"), auto_now_add=True)
    device = models.OneToOneField(Device, models.SET_NULL, null=True, editable=False, verbose_name=_("used by"))
    used = models.DateTimeField(_("used"), null=True, editable=False)

    class Meta:
        verbose_name, verbose_name_plural = _("enrolment code"), _("enrolment codes")
        ordering = ["-created"]

    def __str__(self):
        return f"{self.account} · {self.created:%Y-%m-%d %H:%M}"


class Usage(models.Model):
    """Bytes of one device on one day (UTC), as counted by the gateway. The account is kept, because devices come and go."""
    account = models.ForeignKey(Account, models.PROTECT, related_name="usage", verbose_name=_("account"))
    device = models.ForeignKey(Device, models.PROTECT, related_name="usage", verbose_name=_("device"))
    day = models.DateField(_("day"))
    down = models.BigIntegerField(_("download"), default=0)
    up = models.BigIntegerField(_("upload"), default=0)

    class Meta:
        verbose_name, verbose_name_plural = _("usage"), _("usage")
        ordering = ["-day"]
        constraints = [models.UniqueConstraint(fields=["device", "day"], name="one_row_per_day")]
        indexes = [models.Index(fields=["account", "day"])]


class ApiToken(models.Model):
    """Lets the NEXUS app of an administrator use the management API with the role of that user."""
    user = models.ForeignKey(User, models.CASCADE, verbose_name=_("user"))
    name = models.CharField(_("name"), max_length=80, validators=[NAME])
    token_hash = models.CharField(max_length=64, unique=True, editable=False)
    expires = models.DateTimeField(_("valid until"))
    last_used = models.DateTimeField(_("last used"), null=True, editable=False)

    class Meta:
        verbose_name, verbose_name_plural = _("app token"), _("app tokens")

    def __str__(self):
        return self.name


class Event(models.Model):
    """Audit log. Nothing in the panel changes or deletes an entry."""
    class Level(models.TextChoices):
        INFO = "info", _("Information")
        WARNING = "warning", _("Warning")

    at = models.DateTimeField(_("time"), auto_now_add=True, db_index=True)
    level = models.CharField(_("level"), max_length=7, choices=Level, default=Level.INFO)
    actor = models.CharField(_("by"), max_length=170)
    action = models.CharField(_("action"), max_length=60)
    target = models.CharField(_("concerns"), max_length=170, blank=True)
    detail = models.CharField(_("detail"), max_length=500, blank=True)

    class Meta:
        verbose_name, verbose_name_plural = _("event"), _("events")
        ordering = ["-at", "-id"]

    def save(self, *args, **kwargs):
        if self.pk:
            raise RuntimeError("Events are never changed.")
        super().save(*args, **kwargs)
