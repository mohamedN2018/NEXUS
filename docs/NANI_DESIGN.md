# Network Intelligence (NANI)

Code: `src/Nexus.Domain/Intelligence.cs` (rules, pure functions), `src/Nexus.Service/IntelligenceModule.cs` (measurement, actions, storage), `src/Nexus.App/IntelligenceVm.cs`.

It is a set of fixed rules, not a learning model. Every result can be traced to numbers that the page shows.

## Principles

- It never overrides a rule of the user. The only speed limit it can set has the lowest rank in `PolicyArbiter`.
- It has no network code of its own. It uses the modules that the user can operate by hand.
- One automatic action at a time, or no effect could be attributed to it.
- What cannot be measured is unknown. A rule without its figures stays silent.
- Nothing is sent to anyone, apart from the optional ping.

## Levels

| Level | Measures | Recommends | Acts without a question |
|---|---|---|---|
| Manual | Yes | No | No |
| Recommended (default) | Yes | Yes | No |
| Automatic | Yes, always with the ping | Yes | Only the temporary limit for a program that fills the line |

## Measurement

Every five seconds:

- **Extra delay:** time spent in queues. Windows counts the round trips of each TCP connection and knows its fastest one, and the difference is the extra delay. The median over up to 24 connections counts. This sends nothing, but a pure download has almost no round trips to count.
- **Ping (optional):** 1.1.1.1 every five seconds, on the direct way. The fastest answer of the last hour is the normal value.
- **Router:** ping on the local network.
- **DNS answer, download and upload:** from the other modules.

Medians of five minutes are stored for the chart. They are deleted with the rest of the history.

## Conditions

Judged over the last three measurements. "Heavy" means more than 60 percent of the line speed. If the user entered none, the fastest speed seen is used, from 5 Mbit/s down and 1 Mbit/s up.

| Condition | Rule |
|---|---|
| Congested | Extra delay of 60 ms or more, and heavy use by this PC |
| Delay outside this PC | Extra delay of 60 ms or more without heavy use |
| Weak connection to the router | The router needs 25 ms or more without heavy use |
| In heavy use | Heavy, without noticeable delay |
| Everything flows | None of these |
| Not enough data | The extra delay could not be measured |

## Recommendations

| Recommendation | Condition | NEXUS can apply it | Automatic |
|---|---|---|---|
| Hold a program back for 30 minutes | Congested, one program is the cause, no game, no user rule for it, Traffic Management on | Yes | Yes |
| Use a faster DNS provider first | At least 15 ms and 40 percent faster in three checks, five minutes apart | Yes | Never, because it changes who sees the names |
| Turn on Traffic Management | Congested now, or for 15 minutes within a day | No, opens the page | Never, because it cuts connections |
| Enter the line speed | Traffic Management on without it | No | – |
| Enter a lower line speed | Congested although Traffic Management is on, below 90 percent of the entered speed | No | – |
| Improve the way to the router | Weak connection to the router | No | – |
| The delay does not come from this PC | Delay outside this PC | No | – |
| The tunnel is not connected | Tunnel mode without a tunnel | No | – |
| Lower the packet size | The last packet size test lost large packets | No | – |
| VPN was the better route | Best result of a Route Lab test within seven days | No | – |
| An allowance will not last | It would run out before the period ends, judged after a fifth of it | No | – |

**Not now** hides a recommendation for seven days.

With the right line speed, Traffic Management already keeps the queue away. Measured on a line of 20 Mbit/s with eight downloads: 30 to 140 ms of extra delay without it, none with it. The temporary limit is for the cases where that figure is missing or too high.

## Life of an action

Each action stores its reason, the expected effect, the value before, the value after, the result and what is needed to undo it.

1. The limit is 60 percent of the program's speed or of the line, whichever is lower.
2. After 60 seconds the extra delay is measured again. A gain means at least 20 percent and at least 5 ms.
3. Without a gain NEXUS takes the action back, and does not suggest it again for 24 hours. If the program needed less in the meantime, the effect counts as unknown.
4. It ends after 30 minutes, when a game starts, when the user makes a rule for the program, when Traffic Management or the automatic level is turned off, or with **Undo**.
5. The limit exists only in memory, so it cannot survive the service.

Undoing a DNS change restores the old order only if the user has not changed it since.

## Limits

- It sees only this PC. Downloads on other devices appear as delay from outside.
- A ping can be treated differently from other traffic. The figures are indications.
