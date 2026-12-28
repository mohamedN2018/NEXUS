"""Settings come from the environment. There is no default for a secret, so a forgotten one stops the start."""
import os
from pathlib import Path

from django.core.exceptions import ImproperlyConfigured
from django.utils.translation import gettext_lazy as _

BASE_DIR = Path(__file__).resolve().parent.parent


def need(name):
    value = os.environ.get(name, "")
    if not value:
        raise ImproperlyConfigured(f"Set {name}.")
    return value


def split(name, default=""):
    return [x.strip() for x in os.environ.get(name, default).split(",") if x.strip()]


DEBUG = os.environ.get("NEXUS_DEBUG") == "1"
SECRET_KEY = need("NEXUS_SECRET_KEY")
if len(SECRET_KEY) < 40:
    raise ImproperlyConfigured("NEXUS_SECRET_KEY must have at least 40 characters.")
ALLOWED_HOSTS = split("NEXUS_HOSTS") + ["127.0.0.1"]  # The health check of the container asks 127.0.0.1.
CSRF_TRUSTED_ORIGINS = [f"https://{h}" for h in split("NEXUS_HOSTS")]

INSTALLED_APPS = [
    "django.contrib.admin", "django.contrib.auth", "django.contrib.contenttypes", "django.contrib.sessions",
    "django.contrib.messages", "django.contrib.staticfiles", "rest_framework", "fleet",
]
MIDDLEWARE = [
    "fleet.api.limit_size",
    "django.middleware.security.SecurityMiddleware",
    "whitenoise.middleware.WhiteNoiseMiddleware",
    "django.contrib.sessions.middleware.SessionMiddleware",
    "django.middleware.locale.LocaleMiddleware",
    "django.middleware.common.CommonMiddleware",
    "django.middleware.csrf.CsrfViewMiddleware",
    "django.contrib.auth.middleware.AuthenticationMiddleware",
    "django.contrib.messages.middleware.MessageMiddleware",
    "django.middleware.clickjacking.XFrameOptionsMiddleware",
]
ROOT_URLCONF = "panel.urls"
WSGI_APPLICATION = "panel.wsgi.application"
TEMPLATES = [{
    "BACKEND": "django.template.backends.django.DjangoTemplates", "APP_DIRS": True,
    "OPTIONS": {"context_processors": ["django.template.context_processors.request", "django.contrib.auth.context_processors.auth", "django.contrib.messages.context_processors.messages"]},
}]

DATABASES = {"default": {
    "ENGINE": "django.db.backends.postgresql", "HOST": os.environ.get("NEXUS_DB_HOST", "db"), "PORT": os.environ.get("NEXUS_DB_PORT", "5432"),
    "NAME": os.environ.get("NEXUS_DB_NAME", "nexus"), "USER": os.environ.get("NEXUS_DB_USER", "nexus"), "PASSWORD": need("NEXUS_DB_PASSWORD"),
    "CONN_MAX_AGE": 60, "CONN_HEALTH_CHECKS": True, "OPTIONS": {"connect_timeout": 5},
}}
CACHES = {"default": {
    "BACKEND": "django.core.cache.backends.redis.RedisCache", "LOCATION": os.environ.get("NEXUS_REDIS_URL", "redis://redis:6379/0"),
    "KEY_PREFIX": "nexus", "OPTIONS": {"socket_connect_timeout": 2, "socket_timeout": 2},
}}

# Seconds without a sign of a gateway until its devices are given to another one.
GATEWAY_OFFLINE_AFTER = int(os.environ.get("NEXUS_OFFLINE_AFTER", "90"))

AUTH_USER_MODEL = "fleet.User"
AUTH_PASSWORD_VALIDATORS = [
    {"NAME": "django.contrib.auth.password_validation.UserAttributeSimilarityValidator"},
    {"NAME": "django.contrib.auth.password_validation.MinimumLengthValidator", "OPTIONS": {"min_length": 12}},
    {"NAME": "django.contrib.auth.password_validation.CommonPasswordValidator"},
]
DEFAULT_AUTO_FIELD = "django.db.models.BigAutoField"

LANGUAGE_CODE = "en"
LANGUAGES = [("en", _("English")), ("ar", _("Arabic"))]
LOCALE_PATHS = [BASE_DIR / "locale"]
USE_I18N = USE_TZ = True
TIME_ZONE = os.environ.get("NEXUS_TIME_ZONE", "UTC")

STATIC_URL = "static/"
STATIC_ROOT = BASE_DIR / "static"
STORAGES = {"default": {"BACKEND": "django.core.files.storage.FileSystemStorage"}, "staticfiles": {"BACKEND": "whitenoise.storage.CompressedStaticFilesStorage"}}

# Traefik ends TLS and sets this header. Other containers on dokploy-network can reach the panel past it and invent the
# header and the caller's address, so limits per address do not hold against them. Limits per name and per device do.
SECURE_PROXY_SSL_HEADER = ("HTTP_X_FORWARDED_PROTO", "https")
SECURE_SSL_REDIRECT = not DEBUG
SECURE_REDIRECT_EXEMPT = [r"^health$"]
SESSION_COOKIE_SECURE = CSRF_COOKIE_SECURE = not DEBUG
SESSION_COOKIE_AGE = 8 * 3600
SECURE_HSTS_SECONDS = 0 if DEBUG else 30 * 24 * 3600
SECURE_CONTENT_TYPE_NOSNIFF = True
SECURE_REFERRER_POLICY = "same-origin"
X_FRAME_OPTIONS = "DENY"
DATA_UPLOAD_MAX_MEMORY_SIZE = 1024 * 1024

REST_FRAMEWORK = {
    "DEFAULT_RENDERER_CLASSES": ["rest_framework.renderers.JSONRenderer"],
    "DEFAULT_PARSER_CLASSES": ["rest_framework.parsers.JSONParser"],
    # Every view names its own. One that forgets to is closed.
    "DEFAULT_AUTHENTICATION_CLASSES": [],
    "DEFAULT_PERMISSION_CLASSES": ["rest_framework.permissions.IsAdminUser"],
    "DEFAULT_THROTTLE_RATES": {"enroll": "10/min", "device": "60/min", "manage": "240/min", "token": "30/min"},
    "NUM_PROXIES": int(os.environ.get("NEXUS_PROXIES", "1")),
    "EXCEPTION_HANDLER": "fleet.api.on_error",
}

LOGGING = {
    "version": 1, "disable_existing_loggers": False,
    "formatters": {"line": {"format": "{asctime} {levelname} {name} {message}", "style": "{"}},
    "handlers": {"console": {"class": "logging.StreamHandler", "formatter": "line"}},
    "root": {"handlers": ["console"], "level": "INFO"},
}
