using System.Collections.Concurrent;
using LiBot.Application.Interfaces;
using LiBot.Domain.Robot;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Api.Services;

/// <summary>
/// Orchestrates Idle Return to a free PARK endpoint after job completion (P3b)
/// and tracks occupied PARK / CHARGER endpoints for multi-robot Charger Queue (P4).
/// </summary>
public sealed class IdleReturnCoordinator(
    IServiceScopeFactory scopeFactory,
    IRobotSessionRegistry sessions,
    IRobotCommandClient commandClient,
    ILogger<IdleReturnCoordinator> logger)
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _pendingReturns = new();
    private readonly ConcurrentDictionary<Guid, Guid> _reservedParkByRobot = new();
    private readonly ConcurrentDictionary<Guid, Guid> _occupiedChargerByRobot = new();
    private readonly ConcurrentQueue<(Guid RobotId, Guid MapId)> _chargerQueue = new();

    public void CancelIdleReturn(Guid robotId)
    {
        if (_pendingReturns.TryRemove(robotId, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
        _reservedParkByRobot.TryRemove(robotId, out _);
    }

    public void ReleaseCharger(Guid robotId)
    {
        if (_occupiedChargerByRobot.TryRemove(robotId, out _))
        {
            _ = TryDispatchNextQueuedChargerAsync();
        }
    }

    public async Task<Guid?> TryAcquireChargerOrQueueAsync(
        Guid robotId,
        Guid mapId,
        CancellationToken cancellationToken)
    {
        CancelIdleReturn(robotId);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LiBotDbContext>();

        var chargers = await db.Endpoints.AsNoTracking()
            .Where(e => e.MapId == mapId && e.IsActive && e.EndpointType == "CHARGER")
            .OrderBy(e => e.Name)
            .ToListAsync(cancellationToken);

        var occupiedSet = _occupiedChargerByRobot.Values.ToHashSet();
        var freeCharger = chargers.FirstOrDefault(c => !occupiedSet.Contains(c.Id));
        if (freeCharger is not null)
        {
            _occupiedChargerByRobot[robotId] = freeCharger.Id;
            return freeCharger.Id;
        }

        // All CHARGER endpoints are busy: enqueue robot and send it to a free PARK endpoint.
        if (!_chargerQueue.Any(x => x.RobotId == robotId))
            _chargerQueue.Enqueue((robotId, mapId));

        await DispatchToFreeParkAsync(robotId, mapId, db, cancellationToken);
        return null;
    }

    public void ScheduleIdleReturn(Guid robotId, Guid mapId, int idleReturnParkSec)
    {
        CancelIdleReturn(robotId);
        if (idleReturnParkSec < 0)
            return;

        var cts = new CancellationTokenSource();
        _pendingReturns[robotId] = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                if (idleReturnParkSec > 0)
                    await Task.Delay(TimeSpan.FromSeconds(idleReturnParkSec), cts.Token);

                if (cts.IsCancellationRequested)
                    return;

                var session = sessions.Get(robotId);
                if (session is null
                    || session.ConnectionState != RobotConnectionStates.Online
                    || session.LocalizationState != RobotLocalizationStates.Localized
                    || session.ReportedActiveMapId != mapId
                    || session.IsCharging)
                {
                    return;
                }

                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<LiBotDbContext>();

                var hasPendingOrRunning = await db.Jobs.AsNoTracking()
                    .AnyAsync(j => j.RobotId == robotId && (j.Status == "Pending" || j.Status == "Running"), cts.Token);
                if (hasPendingOrRunning)
                    return;

                await DispatchToFreeParkAsync(robotId, mapId, db, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Preempted by a new Job or Auto-Charge.
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Idle return to PARK failed for robot {RobotId}.", robotId);
            }
            finally
            {
                if (_pendingReturns.TryGetValue(robotId, out var current) && ReferenceEquals(current, cts))
                    _pendingReturns.TryRemove(robotId, out _);
                cts.Dispose();
            }
        });
    }

    private async Task DispatchToFreeParkAsync(
        Guid robotId,
        Guid mapId,
        LiBotDbContext db,
        CancellationToken cancellationToken)
    {
        var parks = await db.Endpoints.AsNoTracking()
            .Where(e => e.MapId == mapId && e.IsActive && e.EndpointType == "PARK")
            .OrderBy(e => e.Name)
            .ToListAsync(cancellationToken);

        var reservedSet = _reservedParkByRobot.Values.ToHashSet();
        var freePark = parks.FirstOrDefault(p => !reservedSet.Contains(p.Id)) ?? parks.FirstOrDefault();
        if (freePark is null)
            return;

        _reservedParkByRobot[robotId] = freePark.Id;

        using var reply = await commandClient.SendAsync(
            robotId.ToString("D"),
            new
            {
                command = "start_navigation",
                command_id = Guid.NewGuid().ToString("N"),
                target = new
                {
                    x = freePark.PositionX,
                    y = freePark.PositionY,
                    theta = freePark.Theta,
                    endpoint_id = freePark.Id
                },
                timeout_sec = 180
            },
            cancellationToken);

        var root = reply.RootElement;
        var status = root.TryGetProperty("status", out var statusEl) ? statusEl.GetString() : null;
        if (!string.Equals(status, "accepted", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
        {
            _reservedParkByRobot.TryRemove(robotId, out _);
            var msg = root.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : root.GetRawText();
            logger.LogWarning(
                "Robot {RobotId} rejected idle return to PARK '{ParkName}': {Message}",
                robotId,
                freePark.Name,
                msg);
        }
        else
        {
            logger.LogInformation(
                "Idle return to PARK '{ParkName}' accepted by robot {RobotId}.",
                freePark.Name,
                robotId);
        }
    }

    private async Task TryDispatchNextQueuedChargerAsync()
    {
        while (_chargerQueue.TryDequeue(out var next))
        {
            var session = sessions.Get(next.RobotId);
            if (session is null || session.ConnectionState != RobotConnectionStates.Online)
                continue;

            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LiBotDbContext>();
            var chargers = await db.Endpoints.AsNoTracking()
                .Where(e => e.MapId == next.MapId && e.IsActive && e.EndpointType == "CHARGER")
                .OrderBy(e => e.Name)
                .ToListAsync();

            var occupiedSet = _occupiedChargerByRobot.Values.ToHashSet();
            var freeCharger = chargers.FirstOrDefault(c => !occupiedSet.Contains(c.Id));
            if (freeCharger is null)
            {
                _chargerQueue.Enqueue(next);
                return;
            }

            _reservedParkByRobot.TryRemove(next.RobotId, out _);
            _occupiedChargerByRobot[next.RobotId] = freeCharger.Id;

            await commandClient.PublishCommandAsync(
                next.RobotId,
                "start_navigation",
                new
                {
                    command_id = Guid.NewGuid().ToString("N"),
                    target = new
                    {
                        x = freeCharger.PositionX,
                        y = freeCharger.PositionY,
                        theta = freeCharger.Theta,
                        endpoint_id = freeCharger.Id
                    },
                    speed_mode = "NORMAL",
                    obstacle_policy = "WAIT_RESUME",
                    timeout_sec = 180
                },
                180);
            return;
        }
    }
}
