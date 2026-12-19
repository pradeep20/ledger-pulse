using LedgerPulse.Api.Contracts;
using LedgerPulse.Api.Persistence;
using LedgerPulse.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Api.Endpoints;

public static class LedgerEndpoints
{
    public static void MapLedgerEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        api.MapGet("/accounts", (LedgerDbContext db, CancellationToken ct) =>
            db.Accounts.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct));

        api.MapGet("/transfers", async (LedgerDbContext db, CancellationToken ct) =>
        {
            var transactions = await db.JournalTransactions.AsNoTracking()
                .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
                .Take(50).Include(t => t.Entries).ToListAsync(ct);
            return transactions.Select(t => t.ToDto());
        });
        api.MapPost("/transfers", async (TransferRequest request, LedgerService ledger, CancellationToken ct) =>
        {
            var result = await ledger.TransferAsync(request, ct);
            if (result.Transaction != null) return Results.Ok(result.Transaction);
            if (result.Blocked != null) return Results.Conflict(result.Blocked);
            return Results.Problem(detail: result.Error, statusCode: result.Status);
        });

        api.MapPost("/settlements", async (SettlementRequest request, ReconciliationService service,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.ExternalReferenceId) ||
                !LedgerService.Fits(request.SettledAmount))
                return Results.BadRequest("A reference and numeric(18,4) settlement amount are required.");
            return Results.Ok(await service.ProcessAsync(request, ct));
        });

        api.MapGet("/alerts", async (LedgerDbContext db, CancellationToken ct) =>
        {
            var alerts = await db.ReconciliationAlerts.AsNoTracking()
                .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).ToListAsync(ct);
            return alerts.Select(a => a.ToDto());
        });
        api.MapPatch("/alerts/{id:guid}/resolve", async (Guid id, LedgerDbContext db, CancellationToken ct) =>
        {
            await db.ReconciliationAlerts.Where(a => a.Id == id && a.ResolvedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.ResolvedAt, DateTimeOffset.UtcNow), ct);
            var alert = await db.ReconciliationAlerts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
            return alert == null ? Results.NotFound() : Results.Ok(alert.ToDto());
        });

        var simulator = api.MapGroup("/simulator");
        simulator.MapGet("/status", (TrafficSimulatorService service) => service.Status);
        simulator.MapPost("/start", (TrafficSimulatorService service) =>
        {
            service.Start();
            return service.Status;
        });
        simulator.MapPost("/stop", async (TrafficSimulatorService service) =>
        {
            await service.Stop();
            return service.Status;
        });
        simulator.MapPost("/chaos", (TrafficSimulatorService service, CancellationToken ct) =>
            service.TriggerChaos(ct));
    }
}
