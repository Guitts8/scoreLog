# scoreLog

A leaderboard API for a Unity game, built to be hard to cheat. ASP.NET Core (.NET 10), PostgreSQL with
EF Core migrations, Docker Compose for local runs, and integration tests that run against a real database.

The interesting part is the **threat model**: each anti-cheat defence below exists because of a specific
attack, has a test that performs that attack, and comes with an honest note on what it does *not* stop.

![Leaderboard page](docs/images/leaderboard.png)

## How a score gets onto the board

```mermaid
sequenceDiagram
    participant G as Game (Unity)
    participant A as scoreLog API
    participant D as PostgreSQL
    G->>A: POST /players {name}
    A->>D: insert player (unique name)
    A-->>G: access token (JWT)
    G->>A: POST /matches  (Bearer JWT)
    A->>D: insert match: Pending, started_at = server clock
    A-->>G: match ticket (signed, bound to player + match)
    Note over G: the player plays
    G->>A: POST /scores {ticket, score}  (Bearer JWT)
    A->>A: verify ticket signature, owner, plausibility
    A->>D: UPDATE ... WHERE status = 'Pending'  (one winner)
    A-->>G: 201 accepted / 422 rejected / 409 already used
    Note over A,D: anyone: GET /leaderboard
```

| Endpoint | Auth | Purpose |
| --- | --- | --- |
| `POST /players` | none | Register a guest player `{ "name": "..." }`; returns `accessToken`. |
| `GET /players/me` | JWT | Check that a stored token still works. |
| `POST /matches` | JWT | Start a match; returns `matchId`, `ticket`, `startedAt`, `ticketExpiresAt`. No body. |
| `POST /scores` | JWT | Finish a match: `{ "ticket": "...", "score": 1234 }`. |
| `GET /leaderboard?limit=10` | none | Best accepted score per player (1–100 rows). |
| `GET /` | none | The leaderboard page. |
| `GET /health` | none | Liveness + database check. |

Errors are [RFC 9457 problem details](https://www.rfc-editor.org/rfc/rfc9457). In Development the OpenAPI
document is at `/openapi/v1.json`.

## Threat model

**What we protect:** the integrity of the leaderboard (every row is a score from a match the server saw
start, submitted once, by the player who started it, and physically possible in the time it took), the
visitors of the leaderboard page, and the availability of the API.

**Who attacks:** a player who controls their own game client completely: they can read its memory,
decompile it, replay or forge HTTP requests, script them, and use many IP addresses. They do **not** have
the server's signing keys or database access.

**Trust boundary:** everything that comes from the client is untrusted, including timestamps and the
"duration" of a match. Only the server clock and the server's signatures are trusted.

| # | Attack | Defence | Tests |
| --- | --- | --- | --- |
| T1 | Post a score without playing (`curl /scores`) | **Ticket required.** A score must come with a ticket that only `POST /matches` issues, signed with HMAC-SHA256. Missing → 400; forged, tampered or expired → 403. | `ScoreSubmissionTests`: `Submit_WithoutTicket_Returns400`, `Submit_WithGarbageTicket_Returns403`, `Submit_WithTicketPointingToAnotherMatch_Returns403`, `Submit_WithExpiredTicket_Returns403` |
| T2 | Use the access token as a ticket, or vice versa (token confusion) | Separate keys, separate `aud`, and a dedicated `typ` header (`match-ticket+jwt`). The app refuses to start if both keys are equal. | `Submit_WithAccessTokenInsteadOfTicket_Returns403`, `StartupValidationTests` |
| T3 | Steal another player's ticket and submit it | The ticket's `sub` must equal the JWT's `sub`. A stolen ticket is refused **without** being spent, so the victim can still submit. | `Submit_WithAnotherPlayersTicket_Returns403AndDoesNotBurnIt` |
| T4 | Replay a good submission (same ticket twice, or 20 at once) | **Single use.** One atomic `UPDATE … WHERE status = 'Pending'`. PostgreSQL row locking means exactly one concurrent request finds the row pending; the rest get 409. | `Submit_SameTicketTwice_SecondIsRejectedAndFirstScoreKept`, `Submit_SameTicketConcurrently_ExactlyOneIsAccepted` |
| T5 | Submit a score impossible for the time played | **Plausibility rules** (configurable, see below): minimum and maximum match duration, maximum points per second, absolute ceiling. Duration = submission time − `started_at`, both from the server clock; the client cannot send a start time. | `ScorePlausibilityTests`, `StartMatch_UsesServerClock_IgnoringAnyClientSuppliedStartTime` |
| T6 | Probe the limits: retry one ticket with lower and lower scores | A rejected score **spends the ticket**, and the 422 response is deliberately generic. The exact reason is stored on the match and logged, for moderation. | `Submit_AfterRejection_TicketIsSpent`, `Submit_Rejected_DoesNotRevealWhichRuleFailed`, `Submit_ImpossibleScore_IsRejectedAndAudited` |
| T7 | Flood the API, create accounts in bulk, farm matches | **Rate limiting.** Per client address for every request (IPv6 grouped by /64), a stricter per-address limit on registration, and a per-player limit on gameplay keyed on the JWT, so switching IPs does not reset it. 429 + `Retry-After`. | `RateLimitTests` |
| T8 | Stored XSS through the player name shown on the leaderboard | **Allowlist** at registration: 3–16 chars of ASCII letters, digits, `_`, `-`, single inner spaces. Refused, not "sanitised". Covers HTML, quotes, newlines (`\z`, not `$`), zero-width and homoglyph characters. **Plus** defence in depth on the page: `textContent` only, and a CSP without `unsafe-inline`. | `Register_WithUnsafeName_IsRejectedAndNothingIsStored`, `PageTests` |
| T9 | Forge an access token (`alg: none`, wrong key, edited payload, expired) | Issuer, audience, algorithm (HS256 only), signature and lifetime all validated. Keys must be ≥ 256 bits, checked at startup without echoing them. | `PlayerTests.Me_With*`, `StartupValidationTests` |
| T10 | Impersonate a name (`Alice` vs `ALICE`, two signups racing) | Case-insensitive unique index; the database, not a "check then insert", decides. | `Register_SameNameWithDifferentCase_Returns409`, `Register_SameNameConcurrently_ExactlyOneSucceeds` |

Supporting choices: SQL is always parameterised (the one raw query uses a `FormattableString`); the
container runs as a non-root user; CI actions are pinned to commit SHAs with read-only permissions; NuGet
audit fails the build on known-vulnerable packages; Dependabot keeps everything updated.

### What this does not stop (residual risk)

Being clear about the limits is part of the design:

- **Plausible fake scores.** The server does not simulate the game, so the game client is authoritative over
  *what happened* in a match. A cheater who plays slowly and then submits the maximum plausible score gets on
  the board. Rules T5/T6 cap the damage; they do not remove it. Real fixes are game-specific: server-side
  replay validation (send inputs, re-simulate), or making the server authoritative for scoring events.
- **Bots playing for real.** Indistinguishable from a skilled player at this layer.
- **Multiple accounts.** Guest registration is free. Rate limits slow down bulk creation; they do not stop
  someone with many addresses over a long time.
- **Token theft.** A guest has no password: whoever holds the access token *is* that player until it expires
  (7 days by default). There is no revocation list.
- **Rate limits are per instance and in memory.** With several API replicas each has its own counters; a
  shared store (e.g. Redis) would be needed. Behind a reverse proxy, configure forwarded headers with the
  proxy as the only trusted source, or all clients share the proxy's address.
- **Network-level DoS** is out of scope for application code.
- **Non-ASCII names** (`João`, `Zoë`) are refused. That is a deliberate trade-off against homoglyph
  impersonation; supporting them safely would need Unicode confusable detection.

## Configuration

Settings come from `appsettings.json`, environment variables (`Section__Key`) or any other ASP.NET Core
configuration source. Invalid values stop the API at startup.

### Score rules: game design, not security constants

| Key | Default | Meaning |
| --- | --- | --- |
| `ScoreRules:MinMatchDuration` | `00:00:05` | Shorter matches are refused. |
| `ScoreRules:MaxMatchDuration` | `00:30:00` | Longer matches are refused (must be ≤ `Tickets:Lifetime`). |
| `ScoreRules:MaxPointsPerSecond` | `50` | Fastest sustained scoring a human can reach. |
| `ScoreRules:MaxScore` | `1000000` | Ceiling for one match. |

> The defaults are **placeholders**. They belong to the game designer: measure real sessions (scores and
> durations of honest players, top percentiles) and set the limits just above them.

### Secrets and limits

| Key | Default | Notes |
| --- | --- | --- |
| `ConnectionStrings:Default` | – | PostgreSQL connection string. |
| `Jwt:SigningKey` | – | ≥ 32 bytes. Supply via environment or a secret store. |
| `Jwt:Lifetime` | `7.00:00:00` | Access token lifetime. |
| `Tickets:SigningKey` | – | ≥ 32 bytes, must differ from the JWT key. |
| `Tickets:Lifetime` | `01:00:00` | How long a ticket can be redeemed. |
| `RateLimits:PerIp` | 120 / 1 min | Every request per address (IPv6 /64). |
| `RateLimits:Registration` | 5 / 10 min | New players per address. |
| `RateLimits:PerPlayer` | 30 / 1 min | Match starts + submissions per player. |
| `Database:MigrateOnStartup` | `false` | `true` in Development and Compose. With several replicas, migrate as a deploy step instead. |

`appsettings.Development.json` and `compose.yaml` contain keys marked **dev-only**; never reuse them.

## Running it

**With Docker** (API + PostgreSQL):

```bash
docker compose up --build
# API and leaderboard page: http://localhost:8080
scripts/smoke-test.sh http://localhost:8080   # register, play, submit, replay, read the board
```

**Without Docker** (needs the .NET 10 SDK and a PostgreSQL on `localhost:5432`, user/password `postgres`):

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ScoreLog.Api
# Development uses appsettings.Development.json: local database, dev-only keys, migrations on startup.
```

**Tests** run against a real PostgreSQL. Start one (`docker compose up -d db` works) and:

```bash
dotnet test
# other server: SCORELOG_TEST_DB="Host=...;Username=...;Password=..." dotnet test
```

Each test class creates its own database, migrates it, and drops it afterwards, so classes run in parallel.
Time-dependent rules are tested with a fake clock (`TimeProvider`), not with `sleep`.

## Project layout

```
src/ScoreLog.Api/
  Domain/        Player, Match, MatchStatus
  Data/          DbContext and EF Core migrations
  Players/       registration, name allowlist
  Matches/       match start
  Scores/        submission, plausibility rules
  Leaderboard/   ranking query
  Security/      JWT, match tickets, rate limiting, security headers
  wwwroot/       leaderboard page (HTML/CSS/JS, no inline script)
tests/ScoreLog.Api.Tests/   integration tests (xUnit v3 + WebApplicationFactory + PostgreSQL)
scripts/smoke-test.sh       end-to-end check used by CI
docs/ESTUDO.md              study guide (Portuguese)
```

## Using it from Unity

1. On first launch, `POST /players` and keep the `accessToken` (and its `expiresAt`). On later launches,
   `GET /players/me` tells you whether it still works.
2. When a run starts, `POST /matches` and keep the `ticket` in memory.
3. When the run ends, `POST /scores` with the ticket and the score. Treat 409 (already submitted) and 422
   (rejected) as final; retry only on network errors or 429 (respect `Retry-After`).

`UnityWebRequest` with `Content-Type: application/json` and `Authorization: Bearer <token>` is all that is
needed. The leaderboard can be shown in-game from `GET /leaderboard`.
