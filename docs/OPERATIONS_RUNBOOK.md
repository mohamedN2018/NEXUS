# Operations runbook

For whoever runs the panel and the gateways. Commands run in the terminal of the named container in Dokploy.

## Daily picture

| Look at | Healthy |
|---|---|
| Panel → Gateways | Online, last contact under a minute ago |
| Panel → Events, level Warning | Nothing unexpected |
| `nexus-gateway list` in the gateway | The same devices as in the panel |

## When something is wrong

| Symptom | Meaning | What to do |
|---|---|---|
| Panel does not open | Tunnels go on. Usage waits in the gateway and is counted later | Read the log of `nexus-panel-web`. "Set NEXUS_…" names a missing variable |
| `/health` answers 503 | PostgreSQL is away | Read the log of `nexus-panel-db`, check the free disk space |
| Devices report "busy" | Redis is away. Gateways are not affected | Restart `nexus-panel-redis`. It holds nothing of value |
| Gateway offline, tunnels work | The gateway cannot reach the panel | Its log has a line `"event": "panel", "reached": false` with the reason |
| … reason `CERTIFICATE_VERIFY_FAILED` | The domain has no valid certificate | Fix the domain in Dokploy. Checking cannot be switched off |
| … reason `the panel answered 401` | The token is wrong or was replaced | Create a new token (below) |
| … reason `the panel answered 409` with two subnets | Panel and gateway have different subnets | Make `NEXUS_SUBNET` equal to the panel's address |
| "Too many attempts" at sign-in | Ten wrong passwords from one address | Wait 15 minutes. The event names the address |
| Event "the key has changed" | A gateway lost its volume, or another machine uses its token | If you did not expect it, replace the token at once |
| Event `allowance.used_up` | The account was slowed down or blocked | Raise the allowance in its policy. It takes effect within 30 seconds |

## Lost or stolen device

Panel → Devices → select it → **Revoke for ever**. The gateway drops it within 30 seconds, also in the middle of a connection. If the gateway cannot reach the panel at that moment, this happens as soon as it can. To cut it off at once, stop the gateway.

## Replacing secrets

| Secret | How | Effect |
|---|---|---|
| Gateway token | Panel → Gateways → **Create a new access token**, then set `NEXUS_PANEL_TOKEN` and redeploy the gateway | Tunnels stop for a few seconds |
| Key of a device | Done by the device | Its old key ends within 30 seconds |
| Key of a gateway | Delete `/data/server.key` in the gateway and restart it | Every device has to fetch the new key, so all tunnels stop until then |
| `NEXUS_SECRET_KEY` | Change it and redeploy the panel | Everybody signs in again. Unused enrolment codes, app tokens and gateway tokens end |
| App token | Panel → App tokens, delete and create | The app needs the new one |

## Backup

The database holds devices, usage and the audit log. No private key is in it.

```
pg_dump -U nexus -Fc nexus > /tmp/nexus.dump
```

Run it in `nexus-panel-db` and copy the file off the server. To restore into an empty database: `pg_restore -U nexus -d nexus nexus.dump`.

After restoring an old copy, usage since that copy is missing in the panel, but nothing is counted twice.

The volume of a gateway holds its private key. Whoever has a copy can pretend to be this gateway, so protect a backup of it like a password, or make none: a new gateway only needs a new token.

## Clocks

The panel refuses devices whose clock is more than five minutes wrong. Days begin at midnight UTC everywhere.
