# NEXUS Gateway

A WireGuard server in one container. With it, your internet provider sees only encrypted traffic to your own server, and websites see the server's address instead of yours.

It does not make you anonymous. The company that hosts the server can see the addresses that the server contacts, and websites still recognise you by accounts and cookies.

## State

Tested in closed Docker networks on the development PC, alone, together with the control panel, and with the real NEXUS service on Windows. **Not deployed yet**, and not tested over a real internet connection.

## What it does

| Part | Behaviour |
|---|---|
| Devices | Each device has its own key and address. The server never stores a device's private key |
| Isolation | Devices cannot reach each other, the server's other containers, private networks, or cloud metadata addresses |
| This server's public address | Devices reach only ports 80 and 443 there. A port that is hidden by the provider's firewall stays hidden |
| Speed | A limit for all devices together (`NEXUS_TOTAL_MBIT`, default 50), and optional limits per device |
| Usage | Bytes per device and day. Visited addresses are never recorded |
| Rights | Only `NET_ADMIN` for its own network. Not privileged, not on the host network, read-only file system |

## Alone or with the control panel

Without the panel, you add devices with the commands below and import a file in NEXUS.

With the [control panel](SERVER_DEPLOYMENT.md), devices register themselves with a code, and accounts, speed limits and binding data allowances come from the panel. The gateway asks it every 30 seconds and keeps working with the last answer while the panel is away. The commands that change devices are then off, because the panel decides.

## Deployment on Dokploy without the panel

Nothing below happens without the owner's approval.

1. **Inspect.** Run `sh inspect.sh` on the server. It only reads. Continue only without a `STOP` line.
2. **Open one port.** Allow UDP 51820 in the provider's firewall panel. Traefik, domains and other apps are not involved. If a DNS name is wanted, it must point directly to the server, not through the Cloudflare proxy, which does not carry WireGuard.
3. **Create the app.** In Dokploy, add a Compose application with the path `server/gateway/docker-compose.yml`. Set `NEXUS_ENDPOINT` to `<name or address>:51820` and `NEXUS_TOTAL_MBIT` to about half of the server's line.
4. **Add this PC.** Open a terminal in the container and run `nexus-gateway add "My PC"`. The configuration appears once. Save it as a `.conf` file, import it under **Privacy & VPN → Local VPN**, and delete the file.
5. **Check.** Run the leak test in NEXUS, open a website that shows your address, and check that the other apps on the server respond as before.

**Going back:** stop the application in Dokploy and close the port. The gateway changes nothing outside its container. Deleting its volume also deletes the devices.

## Commands

```
nexus-gateway add NAME [--down MBIT] [--up MBIT] [--public-key KEY]
nexus-gateway limit NAME [--down MBIT] [--up MBIT]
nexus-gateway remove NAME
nexus-gateway list
```

## Tests

```
cd server/gateway/tests
python -m unittest -v
```

They need Docker and about a minute. They use their own project, `nexus-gateway-test`, and publish no ports.
