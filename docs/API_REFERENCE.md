# Control panel API, version 1

For people who write a client or a gateway. The panel is described in [SERVER_DEPLOYMENT.md](SERVER_DEPLOYMENT.md).

All requests and answers are JSON over HTTPS. Certificates must be verified. An error always looks like this:

```json
{"error": "stable code", "message": "text in the language of the request"}
```

Invalid forms also carry `fields`. Programs decide by `error`, never by `message`.

## Who is asking

| Caller | Proof |
|---|---|
| Device | Signs every request with an ECDSA P-256 key that never leaves the device |
| Gateway | `Authorization: Bearer <gateway token>` |
| App of an administrator | `Authorization: Bearer <app token>`, with the role of its user |

### Signing a request

| Header | Value |
|---|---|
| `X-Nexus-Device` | Device id |
| `X-Nexus-Time` | Unix time in seconds. More than 300 seconds off is refused with `clock` |
| `X-Nexus-Nonce` | 16 to 64 characters, new for each request. A repeated one is refused with `replay` |
| `X-Nexus-Signature` | Base64 of the DER signature (ECDSA with SHA-256) |

The signed text has five lines, joined by a single line feed, without one at the end:

```
METHOD
path with query
time
nonce
SHA-256 of the body in lowercase hex (of nothing, if there is no body)
```

## Devices

| Request | Purpose |
|---|---|
| `POST /api/v1/enroll` | Registers a device: `code`, `name`, `signing_key` (SubjectPublicKeyInfo, Base64), `wg_public_key`, `version`. Not signed. Answers 201 with the device state |
| `GET /api/v1/device` | Device state. Also moves the device to another gateway when its own has been silent for 90 seconds |
| `DELETE /api/v1/device` | Revokes this device for ever |
| `POST /api/v1/device/key` | New `wg_public_key`. The old one ends at the next contact of the gateway |
| `GET /api/v1/device/gateways` | Gateways to choose from. The device measures the delay itself |
| `POST /api/v1/device/gateways` | Chooses `gateway` |

Device state:

```json
{
  "id": "…", "name": "Laptop", "status": "active", "account": "Family", "wg_public_key": "…",
  "down_mbit": 20, "up_mbit": 5,
  "allowance": {"used": 1200000, "limit": 10000000, "action": "block", "used_up": false, "start": "2026-12-01", "end": "2027-01-01"},
  "tunnel": {"gateway": "…", "gateway_name": "Frankfurt", "endpoint": "vpn.example.com:51820", "public_key": "…",
             "addresses": ["10.86.0.2/32", "fd86:6e78::2/128"], "dns": "1.1.1.1", "mtu": 1420, "online": true}
}
```

`status` is `pending`, `active` or `suspended`. `tunnel` is null unless the device is active and has a gateway.

## Gateways

`POST /api/v1/gateway/sync`, every 30 seconds:

```json
{
  "public_key": "…", "epoch": "32 hex digits",
  "batches": [{"seq": 7, "usage": [{"id": "device id", "day": "2026-12-28", "down": 1000, "up": 200}]}],
  "handshakes": {"device id": 12},
  "health": {"devices": 3, "connected": 1, "down_mbit": 4.2, "up_mbit": 0.3, "total_mbit": 50, "line_use": 0.084, "uptime": 3600, "version": "1.2.0"}
}
```

The answer holds everything a gateway needs to go on alone:

```json
{
  "accepted": 7, "subnet": "10.86.0.0/24",
  "devices": [{"id": "…", "key": "…", "host": 2, "down_mbit": 20, "up_mbit": null, "group": "1"}],
  "groups": {"1": {"left": 8800000, "limit": 10000000, "slow_mbit": null, "start": "2026-12-01", "until": "2027-01-01", "period": "month", "reset_day": 1}}
}
```

- A batch keeps its number and content until `accepted` reaches it. The panel counts each number once for each `epoch`. A gateway with an empty store begins a new epoch.
- `groups` lists accounts whose allowance is enforced. `slow_mbit` null means: block when `left` is 0. While the panel is away, the gateway begins new periods itself with `period` and `reset_day`.
- A gateway that is switched off in the panel gets an empty list of devices.

## Management

| Request | Right | Purpose |
|---|---|---|
| `GET /api/v1/manage` | View | Devices, accounts, policies, gateways |
| `GET /api/v1/manage/events` | View | The last 200 entries of the audit log |
| `POST /api/v1/manage/codes` | Change | One-time code: `account`, `hours` (1 to 168, default 24), `approve` |
| `POST /api/v1/manage/devices/<id>` | Change | `action`: `approve`, `suspend`, `revoke`, `policy` (with `policy`), `rename` (with `name`) |
| `POST /api/v1/manage/policies` | Change | New policy |
| `POST /api/v1/manage/policies/<id>` | Change | Changes the given fields |

`GET /health` answers `{"ok": true}`, or 503 when the database is away.

## Limits

| Request | Limit |
|---|---|
| Enrolment | 10 a minute for each address |
| Device | 60 a minute for each device |
| Management | 240 a minute for each user |

Beyond them the answer is 429 with `Retry-After`. Without Redis, devices and management get 503 with `error` `busy`, because repeated requests cannot be recognised then. Gateways are not affected.
