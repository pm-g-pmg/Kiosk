using Kiosk.Backend.Data;
using Kiosk.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Services;

public abstract record ServiceResult<T>
{
    public sealed record Success(T Value) : ServiceResult<T>;
    public sealed record Failure(int StatusCode, string Code, string Message) : ServiceResult<T>;
}

/// <summary>Patron sign-in / session lifecycle, as driven by machine agents.</summary>
public sealed class SessionService(
    KioskDb db,
    PasswordService passwords,
    ProfileSecretProtector secrets,
    AuditLog audit,
    TimeProvider clock,
    SettingsService settings)
{

    public async Task<MachineBootResponse> BootAsync(Machine machine, string agentVersion, string? filterMode = null)
    {
        var now = clock.GetUtcNow();
        // The agent just (re)started and has already reverted to the default profile,
        // so any session it had open is over.
        var open = await db.Sessions.Where(s => s.MachineId == machine.Id && s.EndedAt == null).ToListAsync();
        foreach (var s in open) { s.EndedAt = now; s.EndReason = "agent_restart"; }
        machine.AgentVersion = agentVersion.Length > 50 ? agentVersion[..50] : agentVersion;
        machine.LastSeenAt = now;
        machine.FilterMode = filterMode is null ? null : (filterMode.Length > 20 ? filterMode[..20] : filterMode);
        audit.Add($"machine:{machine.Id}", "machine.boot", $"{machine.Name}; closed {open.Count} open session(s); agent {agentVersion}; filter {filterMode ?? "?"}");
        var cred = await DefaultCredentialAsync(machine);
        await db.SaveChangesAsync();
        return await ConfigResponseAsync(machine, cred, open.Count);
    }

    public async Task<MachineBootResponse> ConfigAsync(Machine machine)
    {
        machine.LastSeenAt = clock.GetUtcNow();
        var cred = await DefaultCredentialAsync(machine);
        await db.SaveChangesAsync();
        return await ConfigResponseAsync(machine, cred, 0);
    }

    private async Task<MachineBootResponse> ConfigResponseAsync(Machine machine, TechloqCredential cred, int closed)
    {
        var st = await settings.GetAsync();
        return new MachineBootResponse(machine.Name, cred, st.IdleTimeoutSeconds, closed)
        {
            IdleWarningSeconds = st.IdleWarningSeconds,
            NetworkLossGraceSeconds = st.NetworkLossGraceSeconds,
        };
    }

    private async Task<TechloqCredential> DefaultCredentialAsync(Machine machine)
    {
        var p = await db.Profiles.SingleAsync(x => x.Id == machine.DefaultProfileId);
        return new TechloqCredential(p.Id, p.Label, p.TechloqUserName, secrets.Unprotect(p.EncryptedPassword));
    }

    public async Task<ServiceResult<StartSessionResponse>> StartAsync(Machine machine, StartSessionRequest req)
    {
        var st = await settings.GetAsync();
        var now = clock.GetUtcNow();
        machine.LastSeenAt = now;
        var username = (req.Username ?? "").Trim().ToLowerInvariant();
        var password = req.Password ?? "";

        var patron = username.Length == 0 ? null
            : await db.Patrons.Include(p => p.TechloqProfile).SingleOrDefaultAsync(p => p.Username == username);

        if (patron is null)
        {
            passwords.Verify(passwords.DummyHash, password); // uniform timing
            await audit.WriteAsync($"machine:{machine.Id}", "signin.failed", $"unknown username '{Clip(username)}' on {machine.Name}");
            return Fail(401, ApiErrorCodes.InvalidCredentials, "Incorrect username or password.");
        }

        if (patron.LockedOutUntil is { } until && until > now)
        {
            await audit.WriteAsync($"patron:{patron.Username}", "signin.locked_out", $"on {machine.Name}");
            var mins = Math.Max(1, (int)Math.Ceiling((until - now).TotalMinutes));
            return Fail(423, ApiErrorCodes.LockedOut, $"Too many failed attempts. Try again in {mins} minute(s).");
        }

        if (!passwords.Verify(patron.PasswordHash, password))
        {
            patron.FailedLoginCount++;
            var detail = $"bad password on {machine.Name} (attempt {patron.FailedLoginCount})";
            if (patron.FailedLoginCount >= st.MaxFailedSignIns)
            {
                patron.LockedOutUntil = now.AddMinutes(st.LockoutMinutes);
                patron.FailedLoginCount = 0;
                detail += $"; locked out for {st.LockoutMinutes} min";
            }
            audit.Add($"patron:{patron.Username}", "signin.failed", detail);
            await db.SaveChangesAsync();
            return Fail(401, ApiErrorCodes.InvalidCredentials, "Incorrect username or password.");
        }

        patron.FailedLoginCount = 0;
        patron.LockedOutUntil = null;

        if (patron.Status != PatronStatus.Active)
        {
            audit.Add($"patron:{patron.Username}", "signin.denied", $"account disabled; on {machine.Name}");
            await db.SaveChangesAsync();
            return Fail(403, ApiErrorCodes.PatronDisabled, "This account is disabled. Please see the front desk.");
        }

        if (patron.TechloqProfile is null)
        {
            audit.Add($"patron:{patron.Username}", "signin.denied", $"no filtering profile assigned; on {machine.Name}");
            await db.SaveChangesAsync();
            return Fail(403, ApiErrorCodes.NoProfileAssigned, "Your account isn't set up yet. Please see the front desk.");
        }

        var elsewhere = st.AllowConcurrentSessions ? null : await db.Sessions.Include(s => s.Machine)
            .Where(s => s.PatronId == patron.Id && s.EndedAt == null && s.MachineId != machine.Id)
            .FirstOrDefaultAsync();
        if (elsewhere is not null)
        {
            audit.Add($"patron:{patron.Username}", "signin.denied", $"already signed in on {elsewhere.Machine?.Name}; tried {machine.Name}");
            await db.SaveChangesAsync();
            return Fail(409, ApiErrorCodes.SessionActive,
                $"You are already signed in on {elsewhere.Machine?.Name}. Sign out there first, or ask the front desk.");
        }

        // Any session still open on THIS machine is superseded (the agent only starts a session from the locked state).
        foreach (var s in await db.Sessions.Where(s => s.MachineId == machine.Id && s.EndedAt == null).ToListAsync())
        {
            s.EndedAt = now; s.EndReason = "superseded";
        }

        var minutes = patron.MaxSessionMinutes ?? st.DefaultSessionMinutes;
        var profile = patron.TechloqProfile;
        var session = new SessionLog
        {
            PatronId = patron.Id,
            PatronUsername = patron.Username,
            MachineId = machine.Id,
            ProfileId = profile.Id,
            ProfileLabel = profile.Label,
            StartedAt = now,
            ExpiresAt = now.AddMinutes(minutes),
            SwitchResult = SwitchResult.Pending,
            LastHeartbeatAt = now,
        };
        db.Sessions.Add(session);
        patron.LastSignInAt = now;
        audit.Add($"patron:{patron.Username}", "signin.ok", $"on {machine.Name}; profile '{profile.Label}' released to agent; {minutes} min");
        await db.SaveChangesAsync();

        var cred = new TechloqCredential(profile.Id, profile.Label, profile.TechloqUserName, secrets.Unprotect(profile.EncryptedPassword));
        return new ServiceResult<StartSessionResponse>.Success(
            new StartSessionResponse(session.Id, patron.DisplayName, cred, session.ExpiresAt, st.IdleTimeoutSeconds)
            {
                IdleWarningSeconds = st.IdleWarningSeconds,
                NetworkLossGraceSeconds = st.NetworkLossGraceSeconds,
            });
    }

    public async Task<bool> RecordSwitchResultAsync(Machine machine, long sessionId, SwitchResultRequest req)
    {
        var s = await db.Sessions.SingleOrDefaultAsync(x => x.Id == sessionId && x.MachineId == machine.Id);
        if (s is null) return false;
        s.SwitchResult = req.Success ? SwitchResult.Succeeded : SwitchResult.Failed;
        if (!req.Success) s.Error = Clip(req.Error ?? "unknown error", 1000);
        audit.Add($"machine:{machine.Id}", req.Success ? "switch.ok" : "switch.failed",
            $"session {s.Id}; profile '{s.ProfileLabel}'" + (req.Success ? "" : $"; {req.Error}"));
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<SessionHeartbeatResponse?> HeartbeatAsync(Machine machine, long sessionId)
    {
        var now = clock.GetUtcNow();
        var s = await db.Sessions.Include(x => x.Patron)
            .SingleOrDefaultAsync(x => x.Id == sessionId && x.MachineId == machine.Id);
        if (s is null) return null;
        machine.LastSeenAt = now;
        s.LastHeartbeatAt = now;
        await db.SaveChangesAsync();

        string? stop =
            s.EndedAt is not null ? "This session has ended." :
            s.EndRequested ? "You were signed out by the front desk." :
            s.Patron is null ? "This account no longer exists." :
            s.Patron.Status != PatronStatus.Active ? "This account has been disabled." :
            s.Patron.TechloqProfileId != s.ProfileId ? "Your account settings were changed. Please sign in again." :
            now >= s.ExpiresAt ? "Your session time is up." :
            null;
        return new SessionHeartbeatResponse(stop is null, stop, s.ExpiresAt);
    }

    public async Task<bool> EndAsync(Machine machine, long sessionId, EndSessionRequest req)
    {
        var s = await db.Sessions.SingleOrDefaultAsync(x => x.Id == sessionId && x.MachineId == machine.Id);
        if (s is null) return false;
        if (s.EndedAt is null)
        {
            s.EndedAt = clock.GetUtcNow();
            s.EndReason = Clip(req.Reason, 50);
            if (req.Error is not null) s.Error = Clip(req.Error, 1000);
            audit.Add($"machine:{machine.Id}", "session.end", $"session {s.Id} ({s.PatronUsername}); reason {s.EndReason}"
                + (req.Error is null ? "" : $"; {req.Error}"));
            await db.SaveChangesAsync();
        }
        return true;
    }

    /// <summary>Closes sessions whose agent has gone silent (machine crashed / lost network).</summary>
    public async Task<int> CloseStaleAsync()
    {
        var cutoff = clock.GetUtcNow().AddMinutes(-(await settings.GetAsync()).StaleSessionMinutes);
        var stale = await db.Sessions.Where(s => s.EndedAt == null && s.LastHeartbeatAt < cutoff).ToListAsync();
        foreach (var s in stale)
        {
            s.EndedAt = clock.GetUtcNow();
            s.EndReason = "stale";
            audit.Add("system", "session.stale", $"session {s.Id} ({s.PatronUsername}) closed: no heartbeat from agent");
        }
        if (stale.Count > 0) await db.SaveChangesAsync();
        return stale.Count;
    }

    private static ServiceResult<StartSessionResponse> Fail(int status, string code, string msg) =>
        new ServiceResult<StartSessionResponse>.Failure(status, code, msg);

    private static string Clip(string s, int n = 64) => s.Length <= n ? s : s[..n];
}

public sealed class StaleSessionSweeper(IServiceScopeFactory scopes, ILogger<StaleSessionSweeper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var n = await scope.ServiceProvider.GetRequiredService<SessionService>().CloseStaleAsync();
                if (n > 0) log.LogInformation("Closed {Count} stale session(s)", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Stale session sweep failed");
            }
        }
    }
}
