# Techloq integration

## The switch (known)

```
POST https://filter.techloq.com/api/session/login
Content-Type: application/json

{"userName":"<profile user>","password":"<profile password>"}
```

`200 OK` means the switch succeeded. The switch is **device-wide**. Implemented in
`src/Kiosk.Agent.Core/TechloqSwitcher.cs`:

- The JSON field names are exact (`userName`, `password`); a test asserts the precise body.
- **Only `200` counts as success.** Anything else, a timeout (15 s) or a connection error is a failure
  and triggers the fail-safe. Optionally, `Agent:TechloqSuccessBodyRegex` can also require the body
  to match once the success and failure bodies are known.
- **TLS.** `SslOptions.CertificateRevocationCheckMode = NoCheck`, the same as curl's `--ssl-no-revoke`.
  No custom validation callback is set, so the chain must still validate against the machine trust
  store and the hostname must match. TLS is **not** disabled.
- Failure responses are logged (status + first 300 chars of the body) to the Windows event log and
  to the session record in the admin console. That way real-world failures characterise themselves.
- Redirects are not followed.

## Open items

These come from the brief. Each one shows how to close it with this codebase.

### 1. Contact Techloq about an official integration (primary recommendation)

**Status: Techloq has been contacted.** Record their answer here.

This is still the best path. The endpoint is unofficial and can change without notice. Ask about:

- an official API or MDM integration;
- multi-profile or kiosk support;
- scoped, revocable tokens instead of profile passwords, which would let the backend avoid releasing
  real passwords to PCs (see SECURITY.md, residual risk 1).

The integration is isolated behind `ITechloqSwitcher`, so an official mechanism would replace one
class.

### 2. Capture the failed-login response

On a test PC, from an elevated prompt:

```powershell
& "C:\Program Files\CafeKiosk\Agent\KioskAgent.exe" --probe-techloq
# enter a real profile userName and a deliberately WRONG password
```

It prints the status, headers and body. Also run it with the correct password and compare the two.

- If failure is not a non-200 status, set `Agent:TechloqSuccessBodyRegex` to something only the
  success body matches.
- If failure *is* non-200, no change is needed: non-200 is already treated as failure.

### 3. Capture the logout / revert request

Sign in and out in the Techloq client while recording its traffic. Fiddler Classic with HTTPS
decryption works; if Techloq pins its certificate, use its own logs. Look for a request to
`filter.techloq.com` such as `/api/session/logout`.

- Once found, set `Agent:TechloqLogoutUrl`. The agent then calls it before every revert.
- If it needs a body or a token from the login response, extend `TechloqSwitcher.LogoutAsync`.

Until then, the revert is a login to the PC's default (most-restrictive) profile. That is a correct
revert in itself, because the switch is "become this profile".

### 4. Confirm persistence (reboot, expiry)

Questions to answer on a test PC:

- Sign in a less-restrictive profile and **hard power-off**. On power-on, before Windows logon, which
  profile is active?
- Leave a profile applied for hours or days. Does it expire, and to which profile?

The design is safe either way: the agent reverts on every start and re-asserts the default every
`ReassertDefaultMinutes` while signed out. The answers tell you:

- how large the power-loss window in SECURITY.md really is;
- whether the session time limit needs to stay below a Techloq expiry.

### 5. Decide the kiosk lockdown approach

**Decided.** `deploy/lockdown.ps1` detects the Windows edition, because the café has a mix:

- AppLocker is used on Enterprise/Education.
- Software Restriction Policies are used on Home/Pro.

Desktop mode is the default, so patrons can use any installed program. Shell mode is available for
PCs that should run only listed programs. See SECURITY.md for the details. One thing to verify with
Techloq: that it blocks web-based proxy and VPN sites, because program blocking can't stop those.
