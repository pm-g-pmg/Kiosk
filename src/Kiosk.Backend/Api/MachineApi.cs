using Kiosk.Backend.Data;
using Kiosk.Backend.Services;
using Kiosk.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Backend.Api;

/// <summary>Endpoints used only by the per-PC agent service, authenticated by machine key.</summary>
public static class MachineApi
{
    private const string MachineItem = "kiosk.machine";

    public static void MapMachineApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/machine")
            .AddEndpointFilter(AuthenticateMachine)
            .RequireRateLimiting("machine")
            .DisableAntiforgery();

        g.MapPost("/boot", async (HttpContext ctx, MachineBootRequest req, SessionService svc) =>
            Results.Ok(await svc.BootAsync(M(ctx), req.AgentVersion ?? "unknown", req.FilterMode)));

        g.MapGet("/config", async (HttpContext ctx, SessionService svc) =>
            Results.Ok(await svc.ConfigAsync(M(ctx))));

        g.MapPost("/sessions", async (HttpContext ctx, StartSessionRequest req, SessionService svc) =>
            await svc.StartAsync(M(ctx), req) switch
            {
                ServiceResult<StartSessionResponse>.Success ok => Results.Ok(ok.Value),
                ServiceResult<StartSessionResponse>.Failure f => Results.Json(new ApiError(f.Code, f.Message), statusCode: f.StatusCode),
                _ => Results.StatusCode(500),
            });

        g.MapPost("/sessions/{id:long}/switch-result", async (HttpContext ctx, long id, SwitchResultRequest req, SessionService svc) =>
            await svc.RecordSwitchResultAsync(M(ctx), id, req) ? Results.NoContent() : NotFound());

        g.MapPost("/sessions/{id:long}/heartbeat", async (HttpContext ctx, long id, SessionService svc) =>
            await svc.HeartbeatAsync(M(ctx), id) is { } r ? Results.Ok(r) : NotFound());

        g.MapPost("/sessions/{id:long}/end", async (HttpContext ctx, long id, EndSessionRequest req, SessionService svc) =>
            await svc.EndAsync(M(ctx), id, req) ? Results.NoContent() : NotFound());
    }

    private static IResult NotFound() => Results.Json(new ApiError(ApiErrorCodes.NotFound, "Not found"), statusCode: 404);

    private static Machine M(HttpContext ctx) => (Machine)ctx.Items[MachineItem]!;

    private static async ValueTask<object?> AuthenticateMachine(EndpointFilterInvocationContext fctx, EndpointFilterDelegate next)
    {
        var ctx = fctx.HttpContext;
        var header = ctx.Request.Headers[MachineAuth.HeaderName].ToString();
        if (!MachineKeys.TryParse(header, out var id, out var secret))
            return Results.Json(new ApiError("unauthorized", "Missing or malformed machine key"), statusCode: 401);

        var db = ctx.RequestServices.GetRequiredService<KioskDb>();
        var machine = await db.Machines.SingleOrDefaultAsync(m => m.Id == id);
        if (machine is null || !MachineKeys.Matches(machine.ApiKeyHash, secret))
        {
            var audit = ctx.RequestServices.GetRequiredService<AuditLog>();
            await audit.WriteAsync("unknown", "machine.auth_failed", $"claimed machine id {id}");
            return Results.Json(new ApiError("unauthorized", "Invalid machine key"), statusCode: 401);
        }
        if (!machine.Enabled)
            return Results.Json(new ApiError(ApiErrorCodes.MachineDisabled, "This PC has been disabled by the operator."), statusCode: 403);

        ctx.Items[MachineItem] = machine;
        return await next(fctx);
    }
}
