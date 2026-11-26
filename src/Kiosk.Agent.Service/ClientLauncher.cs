using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Kiosk.Agent.Core;
using Microsoft.Extensions.Options;

namespace Kiosk.Agent.Service;

/// <summary>
/// Watchdog: keeps the kiosk UI running in the active console session. If the patron somehow kills it,
/// the session manager reverts the profile (UI heartbeat lost) and this relaunches the lock screen.
/// Requires running as SYSTEM (uses WTSQueryUserToken / CreateProcessAsUser).
/// </summary>
public sealed class ClientLauncher(IOptions<AgentOptions> options, ILogger<ClientLauncher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var exe = options.Value.ClientExecutable;
        if (string.IsNullOrWhiteSpace(exe))
        {
            log.LogInformation("ClientExecutable not configured; UI watchdog disabled");
            return;
        }
        if (!File.Exists(exe)) log.LogWarning("ClientExecutable {Exe} not found", exe);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { EnsureRunning(exe); }
            catch (Exception ex) { log.LogWarning(ex, "UI watchdog check failed"); }
        }
    }

    private void EnsureRunning(string exe)
    {
        var sessionId = Native.WTSGetActiveConsoleSessionId();
        if (sessionId == 0xFFFFFFFF) return; // no console session (e.g. at the Windows logon screen)

        var name = Path.GetFileNameWithoutExtension(exe);
        var running = Process.GetProcessesByName(name).Any(p =>
        {
            try { return (uint)p.SessionId == sessionId; } finally { p.Dispose(); }
        });
        if (running) return;

        if (!Native.WTSQueryUserToken(sessionId, out var userToken))
        {
            // ERROR_NO_TOKEN: nobody logged on in that session yet.
            var err = Marshal.GetLastWin32Error();
            if (err != 1008) log.LogDebug("WTSQueryUserToken failed: {Err}", err);
            return;
        }
        try
        {
            Launch(userToken, exe);
            log.LogInformation("Launched kiosk UI in session {Session}", sessionId);
        }
        finally { Native.CloseHandle(userToken); }
    }

    private static void Launch(IntPtr userToken, string exe)
    {
        if (!Native.DuplicateTokenEx(userToken, Native.MAXIMUM_ALLOWED, IntPtr.Zero,
                Native.SecurityImpersonation, Native.TokenPrimary, out var primary))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "DuplicateTokenEx");
        IntPtr env = IntPtr.Zero;
        try
        {
            if (!Native.CreateEnvironmentBlock(out env, primary, false)) env = IntPtr.Zero;
            var si = new Native.STARTUPINFO { cb = Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            var cmd = $"\"{exe}\"";
            if (!Native.CreateProcessAsUser(primary, null, cmd, IntPtr.Zero, IntPtr.Zero, false,
                    Native.CREATE_UNICODE_ENVIRONMENT, env, Path.GetDirectoryName(exe), ref si, out var pi))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessAsUser");
            Native.CloseHandle(pi.hThread);
            Native.CloseHandle(pi.hProcess);
        }
        finally
        {
            if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env);
            Native.CloseHandle(primary);
        }
    }

    private static class Native
    {
        public const uint MAXIMUM_ALLOWED = 0x02000000;
        public const int SecurityImpersonation = 2;
        public const int TokenPrimary = 1;
        public const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFO
        {
            public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

        [DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();
        [DllImport("wtsapi32.dll", SetLastError = true)] public static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool DuplicateTokenEx(IntPtr existing, uint access, IntPtr attrs, int impersonationLevel, int tokenType, out IntPtr newToken);
        [DllImport("userenv.dll", SetLastError = true)] public static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
        [DllImport("userenv.dll", SetLastError = true)] public static extern bool DestroyEnvironmentBlock(IntPtr env);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool CreateProcessAsUser(IntPtr token, string? app, string cmdLine, IntPtr procAttrs, IntPtr threadAttrs,
            bool inherit, uint flags, IntPtr env, string? cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
    }
}
