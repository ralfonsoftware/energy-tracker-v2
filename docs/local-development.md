# Local Development

This guide is for developers working on Energy Tracker itself — running the
API and frontend as two live, hot-reloading processes with full debugger
support, rather than as a single built container image. If you just want to
run a finished instance, see [self-hosting.md](self-hosting.md) instead.

Assumes: VS Code, and a terminal (all steps also work from the CLI alone —
VS Code is optional but the debugging instructions assume it).

## Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download), any 11.0 release (`global.json` sets the minimum)
- [Node.js 26+](https://nodejs.org/) and npm
- [Docker](https://docs.docker.com/get-docker/) (used only to run Postgres locally)
- [VS Code](https://code.visualstudio.com/) with the recommended extensions
  (VS Code will prompt you to install these on first open — see
  `.vscode/extensions.json`):
  - **C# Dev Kit** (`ms-dotnettools.csdevkit`) — backend debugging
  - **Playwright Test for VSCode** (`ms-playwright.playwright`) — e2e test runner UI
  - **Tailwind CSS IntelliSense** (`bradlc.vscode-tailwindcss`)

## First-time setup

```bash
git clone <this-repository-url>
cd energy-tracker-v2
cp .env.example .env        # set POSTGRES_PASSWORD to anything for local dev
dotnet tool restore         # installs dotnet-ef, pinned in .config/dotnet-tools.json
npm --prefix web install
docker compose -f docker-compose.yml -f docker-compose.local.yml up postgres -d
./scripts/migrate.sh        # applies EF Core migrations for the host-run API — the API never migrates itself
```

`OIDC_AUTHORITY`/`OIDC_CLIENT_ID`/`OIDC_CLIENT_SECRET` can stay blank for
local dev unless you're specifically working on the sign-in flow — no
bundled local OIDC provider exists (a deliberate, deferred scope), and the
app runs fine without them (`/health`, most other work). Sign-in itself
just won't work until you point them at a real provider app registration —
see [self-hosting.md](self-hosting.md) for what to register. (`/login` also
accepts an optional `returnUrl`, used internally by the Household
member-invitation flow — informational only, nothing to configure.)

When you do set these for local dev, register a **separate** OIDC app for
it — don't point `.env` at the same client the deployed Container App uses
(that one's Client Secret lives in the `OIDC_CLIENT_SECRET` GitHub repo
secret and is provisioned through `main.bicepparam`, per
[../infra/README.md](../infra/README.md#oidc_client_secret--a-second-unrelated-oidc-story-15)).
This is intentional, not a gap to close: local dev's redirect URIs
(`http://localhost:5133/signin-oidc`, `https://localhost:5173/signin-oidc`
per the Safari section below) have no business being registered against the
production client, and vice versa. Two client registrations, one Authority
(or two, if you use different providers) — that's the correct, already-in-
place setup.

## Running the stack for development

Local development runs three things side by side, each independently
restartable:

1. **Postgres** — via Docker (you don't need a local Postgres install)
2. **The API** — via `dotnet run` / `dotnet watch run`, not the Docker image
3. **The frontend** — via the Vite dev server, not the built static files

**One-command start/stop.** `./scripts/dev-up.sh` starts all three in the
background (Postgres via compose, the API through `scripts/run-api.sh`, then
Vite), waits until each answers, and prints the URLs. Pass `--watch` to run
the API under `dotnet watch`. PIDs and logs go to `.dev-run/` (gitignored —
`tail -f .dev-run/api.log`). `./scripts/dev-down.sh` stops all three and
keeps the Postgres data volume; `--volumes` also deletes it. The steps below
are the manual equivalent, still useful when you want one component in a
foreground terminal or a debugger.

This gives you hot reload on both sides and full debugger support, which the
single Docker image build (used for self-hosting) doesn't.

> **A full `docker compose up` runs the API as Production.** Unlike `dotnet run` /
> `scripts/run-api.sh` (Development, which starts with nothing configured), the container
> refuses to start unless `.env` sets a Data Protection certificate or the explicit opt-out
> `DATA_PROTECTION_ALLOW_UNPROTECTED_KEYS=true` (see
> [self-hosting.md](self-hosting.md), "Data Protection keys"), and unless
> `ConnectionStrings__Default` is set (`docker-compose.yml` sets it). Only Development falls
> back to a local default connection string. The Postgres-only command below is unaffected.

### 1. Start Postgres only

```bash
docker compose -f docker-compose.yml -f docker-compose.local.yml up postgres -d
```

This starts just the `postgres` service from `docker-compose.yml` — not the
`api` container. The `docker-compose.local.yml` override additionally
publishes Postgres to `127.0.0.1:5432` so the API, running natively via
`dotnet run` below (not in a container), can reach it; this override is
local-dev-only and is never used for self-hosting, so the self-host
reference deployment (`docker-compose.yml` alone) keeps Postgres unreachable
outside the Docker network by default. Leave the container running; you
only need to repeat this after a reboot or `docker compose down`.

### 2. Run the API

```bash
dotnet run --project src/EnergyTracker.Api
# or, for auto-restart on file changes:
dotnet watch run --project src/EnergyTracker.Api
```

This uses the `http` launch profile in
`src/EnergyTracker.Api/Properties/launchSettings.json`
(`ASPNETCORE_ENVIRONMENT=Development`, listening on `http://localhost:5133`).
The `Database:Provider`/`ConnectionStrings:Default` values fall back to
`Postgres` / `localhost` in code when unset — matching the container started
in step 1 — so no extra configuration is needed for the default path.

Verify it's up: `curl http://localhost:5133/health` → `200`.

### 3. Run the frontend

```bash
npm --prefix web run dev
```

This starts the Vite dev server at `http://localhost:5173` with hot module
reload. `web/vite.config.ts` proxies `/health`, `/api/*`, and the OIDC
full-page routes (`/login`, `/logout`, `/signin-oidc`,
`/signout-callback-oidc`) to `http://localhost:5133` (the API from step 2),
so the frontend can call the API from the browser without CORS issues,
exactly as it will once the two are served together in production. Add new
backend routes under `/api/` to pick up the fetch-call proxy automatically.

Open `http://localhost:5173` in a browser — **not** `http://localhost:5133`;
the API doesn't serve `wwwroot` content usefully in this mode since the
frontend isn't built to disk during `npm run dev`.

### Testing sign-in in Safari (or other cookie-strict browsers)

Sign-in works in Chrome against the plain-HTTP setup above but fails in
Safari with `Correlation failed` / a `CryptographicException` on
`/signin-oidc`. This isn't a bug to route around: the cookie/correlation/
nonce cookies ASP.NET Core's OIDC handler sets are all `SecurePolicy=Always`
(hardcoded — Cookie: `Program.cs`; Correlation/Nonce: the OIDC handler's own
default, not overridable via config), so browsers only store *and send*
them over a connection they consider genuinely TLS. Chrome specifically
exempts `http://localhost` from that rule in both directions (a
Chromium-only dev convenience); Safari doesn't, and neither does production
(Azure Container Apps terminates real TLS at the ingress) — so Safari here
is actually agreeing with production, and plain-HTTP Chrome is the outlier.

Two hops need HTTPS, not just one: the SPA origin (so the cookie is stored
over TLS) **and** the API (because Auth0 POSTs the callback straight back
to whatever `redirect_uri` the API computed — bypassing Vite entirely for
that hop — so if the API only ever saw itself as `http`, that's what
`redirect_uri` says, and Safari won't attach a Secure cookie to that
callback POST no matter how it was obtained).

One-time setup — trust the API's dev cert and export a copy for Vite:

```bash
dotnet dev-certs https --trust
dotnet dev-certs https --trust -ep certs/vite-dev-cert.pem --format Pem -np
```

`scripts/run-api.sh` always launches the `https` profile now, so the API
listens on `https://localhost:7005` *in addition to*
`http://localhost:5133` (both at once — nothing else changes for anyone not
testing Safari). `web/vite.config.ts` picks up the exported cert
automatically: if `certs/vite-dev-cert.{pem,key}` exist,
`npm --prefix web run dev` serves `https://localhost:5173` instead of
`http://localhost:5173`; if they don't, nothing changes. The four OIDC
full-page routes (`/login`, `/logout`, `/signin-oidc`,
`/signout-callback-oidc`) proxy to the API's `https://localhost:7005`
specifically — and because that proxy entry doesn't rewrite the `Host`
header, the API computes `redirect_uri` as `https://localhost:5173/...`
(the SPA's own origin, correct scheme), not the API's bare port — so
sign-in also lands you back on the actual app, not a blank API response.

**Add to your Auth0 app's Allowed Callback URLs**:
`https://localhost:5173/signin-oidc` (keep the existing
`http://localhost:5133/signin-oidc` too, for Chrome/plain-HTTP testing).
**Allowed Logout URLs**, if you exercise `/logout`:
`https://localhost:5173/signout-callback-oidc`.

Open `https://localhost:5173` (not `:5133`, and note `https`) in Safari.
`certs/` is git-ignored — these certs are local-machine-only, like the Data
Protection cert (`DATA_PROTECTION_CERTIFICATE_BASE64`).

## Live browser verification with the test user

For stories where component/integration tests aren't enough — anything touching
auth, ingress, or a real rendered flow you want to see with your own eyes —
`OIDC_TEST_USER_EMAIL`/`OIDC_TEST_USER_NAME`/`OIDC_TEST_USER_PASSWORD` in `.env`
hold a dedicated Auth0 test-user account, separate from any real personal
account, for driving a real OIDC login through Claude-in-Chrome (or manually).

**Approved for live verification.** The project owner has approved signing in
with these `OIDC_TEST_USER_*` values for live verification during story
reviews. Note that Claude-in-Chrome sessions do not type passwords into the
external Auth0 login page themselves — for a review session, either sign in
yourself in the automation browser first (then hand the tab over), or keep an
already-authenticated browser session; the review can then drive everything
after login. Logging off during a check ends that session and needs a manual
sign-in again.

**Log in with the username, not the email.** This tenant's connection
identifies users by username (`OIDC_TEST_USER_NAME`) — the Auth0 hosted
login page's first field is labeled "Benutzername"/"Username" and only
accepts that value; entering `OIDC_TEST_USER_EMAIL` there fails. The email
is stored for reference/account-recovery only.

**A fresh test-user login always hits the household-onboarding screen
first** ("Set up your Household" — Locale/Currency), same as any brand-new
account — there's no pre-seeded household. Complete it before expecting to
see the real Dashboard.

**Skip the passkey-enrollment upsell** ("Passkey für ... auf diesem Gerät
erstellen") if Auth0 shows it after a successful password login — click
"Weiter ohne Passkeys" ("Continue without Passkeys"), don't click "Passkey
erstellen". That screen can trigger the browser's native WebAuthn prompt,
which browser-automation tools can't dismiss or interact with and will
leave the session stuck. Once dismissed with "not asking again" for a given
account, Auth0 stops offering it on subsequent logins.

To reset the test user's household state (e.g. to re-verify onboarding from
scratch), delete its `Household`/related rows from the local Postgres
database directly — there's no in-app account-deletion flow.

## Running it all from VS Code (F5)

The repo ships `.vscode/launch.json` and `.vscode/tasks.json` with three
launch configurations (Run and Debug panel, or `F5`):

- **.NET: Launch API** — builds and starts the API with the debugger
  attached (breakpoints, watch, call stack, the works). Requires Postgres
  already running (step 1 above) — VS Code doesn't start it automatically.
- **Frontend: Launch Chrome against Vite dev server** — starts the Vite dev
  server as a background task, then opens it in a debuggable Chrome instance
  with source maps wired up, so breakpoints set in `.tsx`/`.ts` files in VS
  Code hit directly (no need for browser DevTools).
- **Full stack: API + Frontend** (compound) — runs both of the above
  together. This is the one you want most of the time.

Start Postgres first (`docker compose -f docker-compose.yml -f docker-compose.local.yml up postgres -d`,
or run the `postgres-up` task from the Command Palette → "Tasks: Run Task"),
then press `F5` and pick **Full stack: API + Frontend**.

## Debugging tips

- **Backend breakpoints**: set them anywhere in `src/EnergyTracker.Api`,
  `Infrastructure`, etc. — the C# Dev Kit debugger (`coreclr`) stops there
  when the request path is hit. `dotnet watch run` (CLI-only, no debugger)
  restarts the process on save instead; use the VS Code launch config when
  you need breakpoints.
- **Frontend breakpoints**: set them directly in `.tsx`/`.ts` source in VS
  Code — the launch config maps compiled/HMR'd code back to source via
  source maps. You can also just use browser DevTools (F12) against
  `http://localhost:5173` if you're not using the VS Code launch config.
- **Database**: connect a DB client (e.g. the VS Code PostgreSQL extension,
  `psql`, or TablePlus/DBeaver) to `localhost:5432`, database/user/password
  from your `.env`, to inspect data while debugging. This only works because
  `docker-compose.local.yml` (step 1) publishes the port to `127.0.0.1` for
  local dev — the self-host reference deployment (`docker-compose.yml`
  alone) keeps Postgres unreachable outside the Docker network by default.
- **Switching to the SQL Server provider locally**: run
  `docker compose -f docker-compose.yml -f docker-compose.sqlserver.yml up sqlserver -d`
  instead of step 1, then set `Database__Provider=SqlServer` and
  `ConnectionStrings__Default` (see `docker-compose.sqlserver.yml` for the
  shape) as environment variables before `dotnet run`, or add a
  `appsettings.Local.json` (git-ignored, not currently scaffolded) if you do
  this often.

## Running tests locally

```bash
# Backend — from repo root
dotnet test EnergyTracker.sln

# Before pushing: what CI will check on the backend
dotnet format EnergyTracker.sln                              # fixes whitespace and fixable analyzer findings
dotnet build EnergyTracker.sln --configuration Release -p:TreatWarningsAsErrors=true   # fails on any analyzer warning, like pr-review.yml

# Frontend unit/component tests
npm --prefix web run test          # single run
npm --prefix web run test:watch    # watch mode

# Frontend e2e (Playwright) — builds nothing extra, spins up its own preview server
npm --prefix web run test:e2e
```

The Playwright VS Code extension also gives you a Test Explorer view and
per-test "Run"/"Debug" buttons if you'd rather not use the CLI for e2e tests.

## Common issues

- **Port already in use**: another process is bound to `5133` (API),
  `5173` (Vite), or `5432` (Postgres, published locally via
  `docker-compose.local.yml`). Stop the conflicting process, or change the
  port in `launchSettings.json` / `vite.config.ts` / `docker-compose.local.yml`
  respectively.
- **`/health` returns nothing / connection refused from the frontend**:
  the API (step 2) isn't running, or isn't on `5133`. The Vite proxy target
  is hardcoded to `http://localhost:5133` — if you changed the API's port,
  update `web/vite.config.ts` too.
- **EF Core can't connect**: confirm `docker compose ps` shows `postgres`
  as `healthy`, and that `.env`'s `POSTGRES_PASSWORD` matches what the API
  is using (in Development the API falls back to `energytracker`/`change-me` — the
  `.env.example` defaults — if `ConnectionStrings:Default` isn't set;
  override it via environment variable if your `.env` password differs. A
  container runs as Production and refuses to start without the setting).
- **`relation "DataProtectionKeys" does not exist` (or `Households`,
  `HouseholdInvites`) / sign-in fails with a `CryptographicException`**:
  migrations haven't been applied to this Postgres volume yet — the API
  never runs them. With `docker compose up` the one-shot `migrate` service
  does it before `api` starts (`docker compose logs migrate` if it failed).
  For the host-run `dotnet run` flow (`docker-compose.local.yml`,
  `./scripts/run-api.sh`) run `./scripts/migrate.sh`; the same applies after
  `docker compose down -v`, which wipes the volume along with the schema.
- **Sign-in loops or fails with `Correlation failed` in Safari but works in
  Chrome**: see "Testing sign-in in Safari" above — Safari (correctly)
  refuses the OIDC handler's `Secure` cookies over plain HTTP; Chrome
  silently allows it on `localhost` only.
