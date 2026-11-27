# Café Kiosk: filtered sign-in for internet-café PCs

Each patron signs in at a locked kiosk screen. Their PC is then switched to the **Techloq filtering
profile the operator assigned to them**. When they sign out, go idle, run out of time, or anything
goes wrong, the PC reverts to its **most-restrictive default profile** and locks again.

It runs on a **single shared Windows account** and does not need Active Directory.

## Components

```
                 ┌──────────────────────── café PC (shared Windows user) ────────────────────────┐
                 │                                                                                │
 patron ──────▶  │  KioskClient.exe (WPF)          named pipe            KioskAgent (Windows      │
 types café      │  lock screen + session bar ◀──────────────────▶  service, runs as SYSTEM)    │
 username/pwd    │  runs as the patron's user       no secrets           │        │               │
                 │  (unprivileged, can't see                              │        │ HTTPS POST    │
                 │   any Techloq credential)                              │        ▼               │
                 │                                                        │   filter.techloq.com   │
                 │                                                        │   /api/session/login   │
                 │                                                        │   (device-wide switch) │
                 └────────────────────────────────────────────────────────┼────────────────────────┘
                                                                          │ HTTPS + machine key
                                                                          ▼
                                 ┌─────────────── Kiosk.Backend (ASP.NET Core) ───────────────┐
 operator ──── browser ────────▶ │  Admin console: patrons, Techloq profiles, PCs, sessions,  │
                                 │  audit log, operators.  Machine API for the agents.        │
                                 │  SQLite / PostgreSQL / SQL Server; profile passwords       │
                                 │  encrypted at rest; operator 2FA; runs online or on-site.  │
                                 └────────────────────────────────────────────────────────────┘
```

| Project | What it is |
|---|---|
| `src/Kiosk.Backend` | Central backend + web admin console (ASP.NET Core 8, Razor Pages, EF Core/SQLite). |
| `src/Kiosk.Agent.Core` | Platform-neutral agent logic: session state machine, Techloq switcher, backend client. Unit-tested. |
| `src/Kiosk.Agent.Service` | Windows service host (`KioskAgent.exe`, SYSTEM): named pipe, DPAPI secret store, UI watchdog, admin CLI. |
| `src/Kiosk.Client` | WPF kiosk UI (`KioskClient.exe`): full-screen lock screen, session bar, idle detection. |
| `src/Kiosk.Contracts` | Shared DTOs for the backend API and the local pipe protocol. |
| `deploy/` | `publish.ps1`, `install-agent.ps1`, `lockdown.ps1`, `uninstall-agent.ps1`. |
| `deploy/backend/` | Online hosting: Docker Compose (app + PostgreSQL + automatic HTTPS), key-ring certificate scripts, systemd unit. |
| `docs/` | [DEPLOYMENT.md](docs/DEPLOYMENT.md): hosting options (online, Azure, Windows, Linux). [SECURITY.md](docs/SECURITY.md): how each security requirement is met. [TECHLOQ.md](docs/TECHLOQ.md): the switch mechanism and how to capture the open items. |

## How a session works

1. **Agent starts** (boot, crash, or restart). It always applies the PC's default profile first. If
   the backend is unreachable it uses its cached copy. If it can't confirm the switch, the PC stays
   **locked** (`Faulted`) and the agent keeps retrying.
2. The **patron signs in** at the lock screen. The UI sends their café username and password over the
   local pipe to the agent.
3. The **agent authenticates** them with the backend, using the PC's machine key. The backend checks
   the password, lockout, account status, assigned profile and whether they're signed in on another
   PC. It then logs the session and returns that profile's Techloq credential **to the SYSTEM service
   only**.
4. The **agent switches Techloq** (`POST /api/session/login`). On `200 OK` it reports success and the
   UI unlocks into a small session bar showing the name, time left, app launchers and a sign-out
   button. On failure it re-applies the default, logs the error and refuses the sign-in.
5. **During the session** the agent enforces the rules below. Any one of them triggers a revert to the
   default profile and the lock screen:
   - the time limit (per patron, or the default)
   - the idle timeout (with an on-screen warning)
   - UI heartbeat lost, meaning the client was killed
   - a backend heartbeat every 30 s that sees a force sign-out, a disabled or deleted patron, or a
     changed profile
   - the backend unreachable for longer than the grace period
6. **On sign-out**, the profile reverts first. The backend is told afterwards on a best-effort basis
   (queued if offline). The client then **closes every program the patron started** and **wipes their
   files and browser data** (downloads, documents, cookies, saved logins, history), so the next patron
   on the shared account starts clean.

## Try the kiosk in two minutes (demo mode)

On any Windows 10/11 PC, with no server, no Techloq and nothing installed:

1. Download the `cafe-kiosk` artifact from the latest CI run, or run `deploy\publish.ps1`.
2. Run `Agent\KioskAgent.exe --demo` and leave its window open.
3. Run `Client\KioskClient.exe`. The full-screen sign-in appears.
4. Sign in with **`demo` / `demo`** (5-minute session) or **`short` / `short`** (1 minute, so you see
   the time-up sign-out quickly).
5. Sign out from the session bar. Closing the agent window leaves the kiosk locked on
   "Connecting…", which is the fail-closed behaviour.

To get out of the lock screen, stop `KioskClient.exe` from Task Manager.

Demo mode **never deletes files**. The sign-out wipe only runs as the café account configured at
install (`KioskUser`), so trying it on your own account is safe.

CI runs this exact flow on a Windows machine on every push and keeps screenshots of each screen (the
`kiosk-screenshots` artifact).

## Running the backend

For production, including **running it online**, follow [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). The
recommended route is a small cloud VM with `docker compose up -d`: PostgreSQL plus automatic HTTPS.
The guide also covers Azure App Service, a Windows PC or server in the café, and plain Linux.

To try it locally (requires the .NET 8 SDK):

```bash
cd src/Kiosk.Backend
export Admin__InitialUsername=admin
export Admin__InitialPassword='a-long-initial-password'   # ≥ 12 chars; remove after first start
dotnet run
```

Open the printed URL and sign in. You'll be asked to set up **two-factor sign-in** with any
authenticator app. Then:

1. **Filter profiles**: add the most-restrictive Techloq profile first (give it the highest
   restriction level), then the others.
2. **PCs → Register PC**: choose the default profile. **Copy the machine key now**, because it is
   shown only once.
3. **Patrons → Add patron**: set a username, password and assigned profile.
4. **Settings**: adjust whenever you like, with no restart. Changes reach the PCs within minutes:
   - session length;
   - inactivity sign-out and its warning;
   - lockout after wrong passwords;
   - how long a PC may lose its connection before signing the patron out;
   - whether a patron may use several PCs at once.

## Deploying a café PC

1. Build the packages on Windows with `.\deploy\publish.ps1`, or download the `cafe-kiosk` artifact
   from GitHub Actions CI.
2. On the PC, install and configure the **Techloq client** as usual.
3. Create the shared café account as a **standard (non-admin) user**, and log in as it once.
4. From an elevated PowerShell in the `publish` folder, run:

   ```powershell
   .\install-agent.ps1 -BackendUrl https://kiosk.mycafe.example/ -KioskUser Cafe -Lockdown
   ```

   Paste the machine key when prompted. The script then:
   - installs the agent to `C:\Program Files\CafeKiosk` (users can read but not write);
   - stores the key with DPAPI in `%ProgramData%\CafeKiosk\secrets`, readable by SYSTEM and
     Administrators only;
   - registers the auto-restarting `KioskAgent` service;
   - applies the lockdown (see below).

   The lockdown detects the Windows edition (Home, Pro, Enterprise or Education) and has two modes:

   - **`-Mode Desktop`** (default): patrons get the normal Windows desktop and can use **any installed
     program**. Admin tools are blocked, and so is running programs from Downloads or AppData, so a
     downloaded VPN or proxy can't get around the filter.
   - **`-Mode Shell`**: the kiosk client replaces the desktop entirely. Patrons can open only the
     programs you list in `client.json`.

   If you install a program outside Program Files, allow its folder with `-AllowPath 'D:\Games\*'`.
5. Set up auto-logon for the café account, ideally with Sysinternals *Autologon*, which stores the
   password as an LSA secret. Lock the BIOS and boot order.
6. Optionally edit `C:\Program Files\CafeKiosk\Client\client.json` to change:
   - the café name;
   - session-bar shortcuts;
   - which folders are wiped after each session;
   - processes that must never be closed. **Add the Techloq client's tray process here if it has
     one.**

   Put shortcuts you want to keep on `C:\Users\Public\Desktop`, because the café user's own Desktop
   is wiped after each session.

**Pilot without filtering.** Until the Techloq side is finalised, set `"FilterMode": "Off"` in
`Agent\appsettings.json` and restart the `KioskAgent` service. Everything else works for real: sign-in,
time limits, idle sign-out, the wipe, and the audit log. The admin console marks those PCs
**filtering OFF** and shows a dashboard warning. You still need one Techloq profile entry in the
console, because PCs and patrons reference one; any placeholder values work.

Agent settings (`Agent\appsettings.json`). These are rarely changed. Network-loss grace and the idle
warning come from the console's Settings page and override the local values.

| Setting | Default | Meaning |
|---|---|---|
| `TechloqLogoutUrl` | `null` | Set once captured. Called before every revert. |
| `TechloqSuccessBodyRegex` | `null` | If set, a `200` body must match it to count as success. |
| `UiHeartbeatTimeoutSeconds` | 20 | Session ends if the UI stops heartbeating. |
| `SessionHeartbeatSeconds` | 30 | Backend check-in interval (force sign-out latency). |
| `BackendGraceSeconds` | 120 | Revert if the backend is unreachable this long mid-session. 0 = immediately. |
| `ReassertDefaultMinutes` | 30 | Re-apply the default periodically while signed out. 0 = off. |
| `RevertRetrySeconds` | 15 | Retry interval while `Faulted`. |

Agent admin CLI (run elevated):

- `KioskAgent.exe --set-machine-key` stores a new key after you rotate it in the console.
- `KioskAgent.exe --probe-techloq [url]` sends **one** switch request and prints the full response.
  Use it to capture the open Techloq items (see [docs/TECHLOQ.md](docs/TECHLOQ.md)).

Logs go to Event Viewer → Application → source `KioskAgent`.

## Development

```bash
dotnet test Kiosk.sln
```

There are two test suites:

- `Kiosk.Agent.Core.Tests`: the agent state machine. It covers every fail-safe path (time limit,
  idle, UI killed, operator force-out, network loss, revert failure → `Faulted` → recovery, shutdown,
  offline boot) with a fake clock. It also covers the exact Techloq request shape and the TLS handler
  settings.
- `Kiosk.Backend.Tests`: the machine API, admin console, Settings page, two-factor sign-in (TOTP
  checked against the RFC 6238 vectors) via `WebApplicationFactory`. It covers
  auth, lockout, disabled or unassigned patrons, two-PC conflict, force sign-out, cross-machine
  isolation, encryption at rest, the login requirement and CSRF. It also runs an **end-to-end test**
  of the real agent `SessionManager` and `BackendClient` against the real backend. It runs on SQLite by
  default. Set `KIOSK_TEST_PG="Host=…;Username=…;Password=…"` to run the same suite against
  PostgreSQL, which CI also does.

The Windows-only projects (`Kiosk.Agent.Service`, `Kiosk.Client`) compile on Linux with
`EnableWindowsTargeting`. The WPF project needs Microsoft's own .NET SDK build, because distro
packages omit the WindowsDesktop SDK. CI builds, tests and publishes everything on `windows-latest`.

## Open items

See [docs/TECHLOQ.md](docs/TECHLOQ.md#open-items) for the open items and how to close each one with
this codebase.
