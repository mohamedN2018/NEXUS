"""Creates the two roles. Safe to run at every start: rights that an owner added to a role stay."""
from django.contrib.auth.models import Group, Permission
from django.core.management.base import BaseCommand

VIEW = ["policy", "account", "gateway", "device", "enrollmentcode", "usage", "event"]
ROLES = {
    "Viewer": [f"view_{m}" for m in VIEW] + ["view_apitoken", "add_apitoken", "delete_apitoken"],
    "Operator": [f"view_{m}" for m in VIEW] + ["change_device", "add_enrollmentcode", "delete_enrollmentcode", "add_policy", "change_policy", "add_account", "change_account", "view_apitoken", "add_apitoken", "delete_apitoken"],
}


class Command(BaseCommand):
    help = "Creates the roles Viewer and Operator."

    def handle(self, *args, **options):
        for name, rights in ROLES.items():
            group, new = Group.objects.get_or_create(name=name)
            if new:
                group.permissions.set(Permission.objects.filter(content_type__app_label="fleet", codename__in=rights))
                self.stdout.write(f"Role {name} created.")
