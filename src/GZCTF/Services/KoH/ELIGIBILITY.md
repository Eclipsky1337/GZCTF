# KoH team eligibility and bans

A team may take part in a KoH Game challenge when its participation is **Accepted** and its
division may **view the challenge**. `KoHEligibilityService` is the only implementation of this
rule. Verify-team, scoring, the event stream and the proxy all use it, so they always agree.

## What the platform guarantees on its own

When an admin bans or suspends a team, changes its division, or edits division permissions,
`ParticipationRepository` and `DivisionRepository` call `KoHEligibilityNotifier`. The platform
then does the following by itself, with no help from the game backend:

| Concern | Behavior |
| --- | --- |
| Scores | Reports are stored exactly as the backend sent them. When a board is read, results of ineligible teams are dropped and rank results are re-ranked using competition ranking (ties are kept). A ban removes the team from every round, and an unban restores it, because nothing was deleted. |
| Reports | A report that still lists a banned team is accepted. Only IDs that never belonged to the game are rejected (`team_not_eligible`). |
| New connections | A live KoH container is shared by every team, so its GUID is not a secret. `/api/proxy/{id}` requires `?token=<team token>` and admits only eligible teams. The admin preview route `/api/proxy/noinst/{id}` refuses live KoH containers. |
| Open connections | Every proxied connection re-checks its team when eligibility changes, and every 60 s as a fallback. A banned team's connections are closed. |
| Connection limits | Each team gets 8 concurrent connections to a container. One team cannot use up the slots of the others. |

This only covers traffic that goes through the platform proxy. With `PortMappingType=Default`
the container port is published directly and cannot be gated.

## What the backend may do

The backend owns the game state. If the game keeps per-team state (territory, units, resources)
that should stop affecting other teams after a ban, the backend has to remove it. The platform
tells the backend through an event stream:

```
GET {GZCTF_KOH_API_BASE}/events
Authorization: Bearer {GZCTF_KOH_REPORTER_TOKEN}

event: eligibility
data: {"version":"9f3a1c0d5e7b2a46","participationIds":[101,102,105]}

: keep-alive
```

- Each event carries the **complete** list, never a diff. A missed event is corrected by the next
  one. The full list is sent on connect, on every change, and re-checked every 30 s.
- `version` is a hash of the list. The same list always has the same version.
- The stream ends when the reporter token is rotated (the container was recreated). Reconnect
  with the new token.
- To report which list a result was computed with, add `"eligibilityVersion": "<version>"` to
  `PUT /results/{roundId}`. The admin KoH page shows whether each backend is listening and whether
  it is in sync.

Everything in this section is optional. A backend that ignores the stream still scores
correctly, because the platform filters results. It just cannot clean up a banned team's in-game
state.

Call `verify-team` once per player connection, to find out who the player is. There is no need to
re-verify every round: bans arrive through the stream, and scoring never depends on the backend
knowing about them.

### Minimal Python consumer

```python
import json, os, urllib.request

def follow_eligibility(on_change):
    req = urllib.request.Request(
        os.environ["GZCTF_KOH_API_BASE"] + "/events",
        headers={"Authorization": "Bearer " + os.environ["GZCTF_KOH_REPORTER_TOKEN"]},
    )
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    with opener.open(req, timeout=90) as stream:
        event = None
        for raw in stream:
            line = raw.decode().rstrip("\n")
            if line.startswith("event: "):
                event = line[7:]
            elif line.startswith("data: ") and event == "eligibility":
                data = json.loads(line[6:])
                on_change(data["version"], set(data["participationIds"]))
```

Run it in a background thread and reconnect when it returns or raises.
