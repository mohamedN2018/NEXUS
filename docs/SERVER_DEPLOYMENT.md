# Server deployment

For the owner of the Dokploy server. **Nothing here has been deployed yet.** Each step needs the owner's approval.

## Parts

```
NEXUS on Windows ── HTTPS ──► Traefik ──► panel (Django) ──► PostgreSQL, Redis
        │                                    ▲
        └────── WireGuard, UDP ──► gateway ──┘ HTTPS, every 30 seconds
```

The gateway forwards packets without asking the panel. If the panel stops, tunnels, speed limits and allowances go on with the last known settings.

| Part | Folder | Memory limit | Reachable from outside |
|---|---|---|---|
| Panel, PostgreSQL, Redis | `server/control` | 384 + 256 + 96 MB | Through Traefik only |
| Gateway | `server/gateway` | 128 MB | One UDP port |

The gateway also works alone, without the panel. That is described in [GATEWAY.md](GATEWAY.md).

## Where the server has to be

- **On another internet connection than the PCs it protects.** Websites see the public address of the gateway. A server in the same home has the same address and the same provider, so a tunnel to it hides nothing. It is only useful for reaching the internet through home while you are elsewhere.
- **With a public address of its own.** WireGuard needs a UDP port that is reachable from outside. Behind a home router that port has to be forwarded, and behind a provider's shared address (CGNAT) it cannot be. A Cloudflare Tunnel carries the panel, but not WireGuard.
- **The panel may run elsewhere,** also on a home server. Behind a Cloudflare Tunnel it sees one address for all callers, which the note at step 3 is about.

## What changes on the server

- Two new Compose applications with their own networks and volumes.
- One new domain for the panel, entered in Dokploy, and its DNS record.
- One open UDP port in the provider's firewall.

Existing applications, their domains, networks and data are not touched. No package is installed and no kernel setting is changed.

## Steps

1. **Inspect.** Run `sh inspect.sh` from `server/gateway` on the server. It only reads. Do not go on while it prints `STOP`.
2. **Panel.** In Dokploy, create a Compose application with the path `server/control/docker-compose.yml`. Enter the variables of `server/control/.env.example`. Create both secrets with the command in that file and keep a copy outside the server.
3. **Domain.** Add the domain to the service `nexus-panel-web`, port 8000, with HTTPS. Set its DNS record to **DNS only** in Cloudflare. Behind the Cloudflare proxy the panel would see Cloudflare's address for every caller, and one stranger's wrong passwords could lock everybody out.
4. **Owner.** Open a terminal in `nexus-panel-web` and run `python manage.py createsuperuser`. Sign in at the domain.
5. **Gateway in the panel.** In the same terminal run `python manage.py add_gateway "Home" vpn.example.com:51820`. It prints a token once.
6. **Port.** Allow UDP 51820 in the provider's firewall. The name in step 5 must point directly to the server, because the Cloudflare proxy does not carry WireGuard.
7. **Gateway.** Create a second Compose application with the path `server/gateway/docker-compose.yml`. Set `NEXUS_ENDPOINT`, `NEXUS_TOTAL_MBIT` (about half of the server's line), `NEXUS_PANEL_URL` (`https://` and the domain) and `NEXUS_PANEL_TOKEN`. If the server has more public addresses than the one in `NEXUS_ENDPOINT`, list them in `NEXUS_SERVER_ADDRESSES`, so that devices reach only its websites there. `inspect.sh` names them.
8. **First device.** In the panel, add a policy, an account and an enrolment code.
9. **Check.** The gateway is shown as online within a minute. The other applications answer as before.

## A network for Traefik and the panel alone

On `dokploy-network` every application of the server can reach the panel directly, past Traefik, and invent the address of a caller (F7 in the [threat model](THREAT_MODEL.md#risk-register)). Passwords, signatures and codes are still needed, but the limit for wrong attempts can then be avoided. On a server with applications of others:

1. Create a network: `docker network create nexus-edge`.
2. Connect Traefik to it: `docker network connect nexus-edge dokploy-traefik`. This has to be repeated when Dokploy creates Traefik again.
3. Replace `dokploy-network` by `nexus-edge` in `server/control/docker-compose.yml`, and add the label `traefik.docker.network=nexus-edge` to `nexus-panel-web`.

This changes the setup of Traefik, so it is a decision of the owner of the server. It has not been tried on a real server.

## Going back

Stop the two applications in Dokploy, close the UDP port and remove the DNS records. Nothing else was changed. Deleting their volumes also deletes devices, usage and the audit log.

## Updating

Back up the database first ([runbook](OPERATIONS_RUNBOOK.md#backup)). Then redeploy the panel, and after it the gateway. Database changes run at the start of the panel. Updating the gateway cuts tunnels for a few seconds; clients reconnect by themselves.
