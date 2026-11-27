# Security design

This is a filtering product. The Techloq profile passwords are the keys to the filter, and the
patron is the adversary: someone sitting at a live desktop on the shared account who wants a less
restrictive profile.

## The requirements and how they are met

| Requirement (from the brief) | Implementation |
|---|---|
| **The patron never sees profile credentials** | The UI never talks to the backend and never receives a credential. The pipe protocol (`Kiosk.Contracts/AgentIpc.cs`) has no credential field, and a test asserts the response JSON doesn't contain one. The backend releases a Techloq credential only to a request carrying a valid **machine key**, which only the SYSTEM service holds. The credential is held in memory for the switch and never written to disk, except for the *default* (most-restrictive) profile's credential; see below. |
| **The switch runs where the patron can't reach it** | `KioskAgent` is a Windows service running as **LocalSystem**. Its secrets (`%ProgramData%\CafeKiosk\secrets`) are DPAPI-encrypted and ACL'd so only SYSTEM and Administrators can read them, with inherited `Users: Read` stripped. Program files are read-only for Users. A standard user can't stop the service, because the default service DACL doesn't grant that. The service is set to auto-restart. |
| **Profile assignment is admin-only** | Only the authenticated admin console can set `Patron.TechloqProfileId`. A sign-in request carries only a username and password, and the backend looks up the assigned profile itself. If an operator changes a patron's profile mid-session, the session ends on the next heartbeat. |
| **Fail safe** | See [Fail-safe matrix](#fail-safe-matrix). The invariant (enforced in `SessionManager`): the patron profile is applied only while the state is `Active`. Every other path reverts first, and any failure to confirm the revert leaves the PC **locked** (`Faulted`) with retries. |
| **Default = most restrictive** | Each PC has a default profile, applied on agent start, on sign-out and on every failure. The console flags a PC whose default is not the strictest profile. |
| **Encrypt credentials at rest** | Techloq passwords go through ASP.NET Core Data Protection (AES-256-CBC + HMACSHA256). The key ring is stored in the database (or on disk) and is itself encrypted with Azure Key Vault, a certificate, or Windows DPAPI. The backend warns at startup and on the dashboard if it isn't (see [DEPLOYMENT.md](DEPLOYMENT.md)). Operator TOTP secrets are encrypted the same way. Patron and admin passwords are PBKDF2-hashed (ASP.NET Identity hasher). Machine keys are 256-bit random values stored as SHA-256 hashes and compared in constant time. |
| **Kiosk lockdown** | `deploy/lockdown.ps1` detects the Windows edition. In **Desktop mode** (the default) patrons get a normal desktop and can run any *installed* program. Blocked: Task Manager, cmd, PowerShell, registry tools, MMC, script hosts, Control Panel, lock, log-off, fast user switching and browser DevTools. **Programs can't run from user-writable folders** (Downloads, AppData, Temp), so a patron can't run a downloaded portable VPN or proxy to get around the filter. That uses AppLocker on Enterprise/Education and Software Restriction Policies on Home/Pro. **Shell mode** additionally replaces Explorer with `KioskClient.exe` and hides drives. The lock screen covers all monitors, is top-most and can't be closed, and a low-level keyboard hook swallows Win, Alt+Tab, Alt+Esc, Ctrl+Esc and Alt+F4 while locked. The service relaunches the UI into the console session if it dies. |
| **Privacy between patrons** (follows from the shared account) | At the end of every session, and once at start-up after a crash or reboot, the client closes every program started during the session. It also empties Downloads, Desktop, Documents, Pictures, Videos, Music, Temp, Recent and the Chrome, Edge and Firefox profiles (cookies, saved logins, history), and clears the clipboard. Deletion is restricted to paths inside the café user's profile and doesn't follow junctions. **It runs only when the kiosk runs as the café account recorded at install (`KioskUser`)**, so it can never wipe anyone else's account. All of this is tested on Windows in CI. Configured in `client.json`. |
| **Audit everything** | `AuditEvents` records sign-in success and failure (with the reason), lockouts, profile releases, switch success and failure (with the Techloq response), session ends (with the reason), machine boots, failed machine authentication, stale sessions, and every admin action (with before and after values for patron changes and settings), and 2FA enrolment and resets. `Sessions` records patron, PC, profile applied, times, switch result, end reason and error. |

## Fail-safe matrix

| Event | What happens | Test |
|---|---|---|
| Patron signs out | Revert, then tell the backend | `Sign_out_reverts` |
| Time limit reached | Revert ("Your session time is up.") | `Time_limit_reverts` |
| Idle past timeout | UI warns 60 s before; then revert | `Idle_timeout_reverts` |
| Kiosk UI killed or crashed | No heartbeat for 20 s → revert; the watchdog relaunches the lock screen | `Ui_killed_reverts` |
| Operator "Sign out", patron disabled or deleted, profile changed | Backend heartbeat says stop → revert | `Operator_force_sign_out_reverts`, `Changing_patron_profile_ends_session` |
| Network or backend lost mid-session | After the operator's *network-loss grace* (Settings page; 0 = at the first failed 30 s check-in) → revert; the end is reported when back online | `Network_loss_beyond_grace_reverts…`, `Server_grace_setting_overrides_local_config` |
| Switch to the patron's profile fails | Re-apply the default, refuse the sign-in, log the error | `Failed_switch_reverts_to_default…` |
| Revert itself fails | Machine held `Faulted` (locked, sign-in refused), retried every 15 s | `Revert_failure_holds_machine_faulted…` |
| Agent crash or reboot | Service (auto)start always reverts first; the backend closes the old session (`agent_restart`) | `Start_applies_default…`, `Boot_returns_default…` |
| Agent starts with the backend down | Uses the cached default credential; with none cached, `Faulted` | `Start_offline_uses_cached_default`, `…without_cache_is_faulted…` |
| Service stopped or shutdown | Revert during stop | `Shutdown_reverts_active_session` |
| Power loss mid-session | **Depends on Techloq persistence (open item).** On the next boot the agent reverts as soon as it starts. Until that revert is confirmed the agent reports `Reverting`/`Faulted`, so the kiosk UI (which starts locked and stays locked whenever the agent is unreachable or not `Active`) shows only the lock screen. The previous patron's profile may be technically active for those seconds, but nobody can use the PC. | — |
| Unexpected exception anywhere in the state machine | Caught → fail-safe revert | — |

## Residual risks and decisions

1. **The backend must hand a credential to the PC.** The brief prefers that the backend performs the
   switch. That isn't possible with this mechanism: the switch is device-scoped and handled by the
   local Techloq client (that is why it presents its own certificate), so the request must come
   from the PC. The design therefore releases each credential only to the authenticated SYSTEM
   agent, only for an authorised session, over HTTPS, and keeps it in memory only. An attacker with
   **admin or SYSTEM** on a PC can capture the credentials. The lockdown exists to prevent that.
   An official Techloq API or token mechanism would remove this.
2. **The default profile's credential is cached on disk** (DPAPI + SYSTEM/Admins ACL) so the PC can
   fail safe while offline. It is the *most restrictive* profile, so exposing it gains a patron
   nothing.
3. **A patron can talk to the pipe directly.** The pipe allows interactive users. That is
   unavoidable, because the UI runs as the patron. The worst they can do is sign in with their own
   café credentials (getting their own assigned profile), sign out, or keep their own session from
   idling. They can't exceed the server-side time limit, and they can't choose a profile.
4. **Program blocking strength depends on the edition.** AppLocker (Enterprise/Education) is robust.
   Software Restriction Policies (Home/Pro) are deprecated by Microsoft but still enforced; the
   script tells you to verify it by trying to run an `.exe` from Downloads. Neither stops a
   *browser-based* proxy or VPN website. That is the filter's job, so confirm Techloq blocks such
   sites. Programs installed by an administrator into Program Files are trusted, so don't install
   VPN clients on café PCs. Also lock BIOS and boot order, disable USB boot, and never give patrons
   an admin password.
5. **Killing the kiosk client is harmless.** In Desktop mode a patron might find a way to end
   `KioskClient.exe`. The agent then sees the UI heartbeat stop and reverts to the restrictive
   profile within 20 s, and the service relaunches the lock screen.
6. **Brute force.** Per-patron lockout (5 tries, then 5 minutes) and per-IP rate limits on the
   machine API and admin login. Unknown usernames take the same time and return the same error as
   wrong passwords.
7. **Admin console (designed to be online).** It uses:
   - **TOTP two-factor sign-in, required by default** (`Admin:Require2FA`), with replay protection.
     An operator who loses their phone is reset by another operator.
   - Cookie auth (HttpOnly, SameSite=Strict, sliding 8 h).
   - Antiforgery on every POST.
   - A strict CSP, no framing, and HSTS.
   - Admin lockout after 5 failures, plus per-IP rate limits.

   The initial admin is seeded from configuration, and the dashboard nags until
   `Admin:InitialPassword` is removed. You can optionally restrict the console path to the café's IP
   at the proxy.
8. **Network trust.** The agent requires `https://` for the backend. The Techloq call skips only the
   *revocation* check (the `--ssl-no-revoke` equivalent). Chain and hostname validation against the
   machine trust store stay on, and a test pins this.
