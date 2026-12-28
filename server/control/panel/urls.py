from django.contrib import admin
from django.urls import path
from django.utils.translation import gettext_lazy as _

from fleet import api
from fleet.auth import LoginForm

admin.site.login_form = LoginForm
admin.site.site_header = admin.site.site_title = "NEXUS"
admin.site.index_title = _("Devices and gateways")

urlpatterns = [
    path("health", api.health),
    path("api/v1/enroll", api.Enroll.as_view()),
    path("api/v1/device", api.DeviceMe.as_view()),
    path("api/v1/device/key", api.DeviceKey.as_view()),
    path("api/v1/device/gateways", api.DeviceGateway.as_view()),
    path("api/v1/gateway/sync", api.GatewaySync.as_view()),
    path("api/v1/manage", api.ManageOverview.as_view()),
    path("api/v1/manage/events", api.ManageEvents.as_view()),
    path("api/v1/manage/codes", api.ManageCode.as_view()),
    path("api/v1/manage/devices/<uuid:pk>", api.ManageDevice.as_view()),
    path("api/v1/manage/policies", api.ManagePolicy.as_view()),
    path("api/v1/manage/policies/<int:pk>", api.ManagePolicy.as_view()),
    path("", admin.site.urls),
]
