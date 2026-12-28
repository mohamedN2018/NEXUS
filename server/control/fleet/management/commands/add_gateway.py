"""Registers a gateway and prints its token once, for the settings of the gateway container."""
from django.core.management.base import BaseCommand, CommandError

from fleet import services
from fleet.models import Gateway


class Command(BaseCommand):
    help = "Registers a gateway, or gives an existing one a new token."

    def add_arguments(self, parser):
        parser.add_argument("name")
        parser.add_argument("endpoint", help="host:port that devices connect to")
        parser.add_argument("--subnet", default="10.86.0.0")
        parser.add_argument("--region", default="")

    def handle(self, *args, name, endpoint, subnet, region, **options):
        g = Gateway.objects.filter(name=name).first()
        if g is None:
            g = Gateway(name=name, endpoint=endpoint, subnet=subnet, region=region)
            try:
                g.full_clean()
            except Exception as e:  # noqa: BLE001
                raise CommandError(e) from None
            g.save()
            services.record("command line", "gateway.create", g)
        self.stderr.write("Shown once and stored as a hash only. Set it as NEXUS_PANEL_TOKEN of the gateway.")
        self.stdout.write(services.new_gateway_token(g, "command line"))
