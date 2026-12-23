using System.Collections.Concurrent;
using LiBot.Api.Hubs;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Domain.Robot;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Api.Services;

public sealed class RobotSessionRegistry(
    IServiceScopeFactory scopeFactory,
    IServiceProvider serviceProvider,
    IHubContext<RobotHub> hub,
    IEnumerable<IRobotTelemetryUpdatedHandler> telemetryHandlers,
    ILogger<RobotSessionRegistry> logger) : BackgroundService, IRobotSessionRegistry
{
    private static readonly TimeSpan WatchdogOfflineThreshold = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LastSeenSqlThrottle = TimeSpan.FromSeconds(45);

    private readonly ConcurrentDictionary<Guid, SessionState> _sessions = new();

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LiBotDbContext>();
            var onlineRobots = await db.Robots
                .Where(r => r.ConnectionState == RobotConnectionStates.Online)
                .ToListAsync(cancellationToken);

            if (onlineRobots.Count > 0)
            {
                foreach (var robot in onlineRobots)
                {
                    robot.UpdateRuntimeState(
                        RobotConnectionStates.Offline,
                        null,
                        robot.ReportedActiveMapId,
                        null,
                        updateLastSeen: false);
                }
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Reset {Count} stale ONLINE robot(s) to OFFLINE on startup.", onlineRobots.Count);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not reset stale ONLINE robots on startup.");
        }

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(WatchdogInterval, stoppingToken);
                var now = DateTime.UtcNow;

                foreach (var (robotId, session) in _sessions)
                {
                    if (session.ConnectionState == RobotConnectionStates.Online
                        && session.LastSeenAtUtc is DateTime seen
                        && now - seen > WatchdogOfflineThreshold)
                    {
                        await SetOfflineAsync(robotId, session, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Robot session watchdog iteration failed.");
            }
        }
    }

    public RobotSessionSnapshot? Get(Guid robotId) =>
        _sessions.TryGetValue(robotId, out var session) ? session.ToSnapshot() : null;

    public IReadOnlyList<RobotSessionSnapshot> GetAll() =>
        _sessions.Values.Select(s => s.ToSnapshot()).ToList();

    public void MarkConfigSynced(Guid robotId)
    {
        var session = _sessions.GetOrAdd(robotId, id => new SessionState(id));
        session.HasSyncedConfig = true;
    }

    public void Evict(Guid robotId) => _sessions.TryRemove(robotId, out _);

    public async Task UpdateStatusAsync(Guid robotId, string status, CancellationToken cancellationToken = default)
    {
        var normalized = string.Equals(status, "online", StringComparison.OrdinalIgnoreCase)
            ? RobotConnectionStates.Online
            : RobotConnectionStates.Offline;

        var session = _sessions.GetOrAdd(robotId, id => new SessionState(id));
        var now = DateTime.UtcNow;

        var connectionChanged = false;
        await session.PersistLock.WaitAsync(cancellationToken);
        try
        {
            session.ConnectionState = normalized;
            if (normalized == RobotConnectionStates.Online)
                session.LastSeenAtUtc = now;

            if (session.LastPersistedConnectionState != normalized)
            {
                connectionChanged = true;
                await PersistStateAsync(robotId, session, promoteActive: false, updateLastSeen: true, now, cancellationToken);
            }
        }
        finally
        {
            session.PersistLock.Release();
        }

        if (connectionChanged)
            await PublishSessionSignalRAsync(robotId, session, cancellationToken);
    }

    public async Task UpdateTelemetryAsync(
        Guid robotId,
        RobotTelemetryRequest telemetry,
        CancellationToken cancellationToken = default)
    {
        var session = _sessions.GetOrAdd(robotId, id => new SessionState(id));
        var now = DateTime.UtcNow;

        var previousLocState = session.LocalizationState;
        var previousMapId = session.ReportedActiveMapId;
        var locState = NormalizeLocalizationState(telemetry.LocalizationState);
        Guid? reportedMapId = Guid.TryParse(telemetry.ActiveMapId, out var parsedMap) ? parsedMap : null;

        session.ConnectionState = RobotConnectionStates.Online;
        session.LocalizationState = locState;
        session.ReportedActiveMapId = reportedMapId;
        session.NavigationReady = telemetry.NavigationReady;
        session.MappingActive = telemetry.MappingActive;
        session.NavigationActive = telemetry.NavigationActive;
        session.IsCharging = telemetry.IsCharging;
        if (telemetry.BatteryUpdated)
            session.BatteryPct = telemetry.Battery;
        session.LastSeenAtUtc = now;
        session.LatestTelemetry = telemetry;

        var shouldPromote = session.ProvisioningState == RobotProvisioningStates.Registered && session.HasSyncedConfig;
        var stateChanged = session.LastPersistedConnectionState != RobotConnectionStates.Online
            || session.LastPersistedLocalizationState != locState
            || session.LastPersistedReportedMapId != reportedMapId;
        var lastSeenDue = now - session.LastPersistedAtUtc >= LastSeenSqlThrottle;

        if (shouldPromote || stateChanged || lastSeenDue)
        {
            if (await session.PersistLock.WaitAsync(0, cancellationToken))
            {
                try
                {
                    await PersistStateAsync(robotId, session, shouldPromote, updateLastSeen: true, now, cancellationToken);
                }
                finally
                {
                    session.PersistLock.Release();
                }
            }
        }

        if (shouldPromote || stateChanged)
            await PublishSessionSignalRAsync(robotId, session, cancellationToken);
        await PublishTelemetrySignalRAsync(robotId, session, telemetry, cancellationToken);

        if (locState == RobotLocalizationStates.Localized
            && reportedMapId is Guid localizedMapId
            && !telemetry.IsCharging
            && (previousLocState != RobotLocalizationStates.Localized || previousMapId != localizedMapId))
        {
            var idleSec = session.EffectiveParams?.IdleReturnParkSec ?? 20;
            serviceProvider.GetService<IdleReturnCoordinator>()
                ?.ScheduleIdleReturn(robotId, localizedMapId, idleSec);
        }

        foreach (var handler in telemetryHandlers)
        {
            try
            {
                await handler.OnTelemetryUpdatedAsync(robotId.ToString("D"), telemetry);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Telemetry handler {Handler} failed for robot {RobotId}.",
                    handler.GetType().Name, robotId);
            }
        }
    }

    private async Task SetOfflineAsync(Guid robotId, SessionState session, CancellationToken cancellationToken)
    {
        await session.PersistLock.WaitAsync(cancellationToken);
        try
        {
            if (session.ConnectionState == RobotConnectionStates.Offline)
                return;

            session.ConnectionState = RobotConnectionStates.Offline;
            await PersistStateAsync(robotId, session, promoteActive: false, updateLastSeen: false, DateTime.UtcNow, cancellationToken);
        }
        finally
        {
            session.PersistLock.Release();
        }

        await PublishSessionSignalRAsync(robotId, session, cancellationToken);
    }

    public Task UpdateMapAsync(Guid robotId, OccupancyGridDto map, CancellationToken cancellationToken = default) =>
        hub.Clients.Group(RobotHub.RobotGroup(robotId))
            .SendAsync("RobotMapUpdated", map, cancellationToken);

    private async Task PersistStateAsync(
        Guid robotId,
        SessionState session,
        bool promoteActive,
        bool updateLastSeen,
        DateTime now,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LiBotDbContext>();
        var robot = await db.Robots.FirstOrDefaultAsync(r => r.Id == robotId, cancellationToken);
        if (robot is null)
            return;

        if (promoteActive && robot.ProvisioningState == RobotProvisioningStates.Registered)
        {
            robot.MarkActive();
            session.ProvisioningState = robot.ProvisioningState;
        }
        else
        {
            session.ProvisioningState = robot.ProvisioningState;
        }

        session.DesiredActiveMapId = robot.DesiredActiveMapId;
        var model = await db.RobotModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == robot.ModelId, cancellationToken);
        if (model is not null)
            session.EffectiveParams = model.GetEffectiveParams(robot.ParamOverrides);

        robot.UpdateRuntimeState(
            session.ConnectionState,
            session.LocalizationState,
            session.ReportedActiveMapId,
            now,
            updateLastSeen);

        await db.SaveChangesAsync(cancellationToken);

        session.LastPersistedConnectionState = session.ConnectionState;
        session.LastPersistedLocalizationState = session.LocalizationState;
        session.LastPersistedReportedMapId = session.ReportedActiveMapId;
        if (updateLastSeen)
            session.LastPersistedAtUtc = now;
    }

    private async Task PublishSessionSignalRAsync(Guid robotId, SessionState session, CancellationToken cancellationToken)
    {
        var snapshot = session.ToSnapshot();
        var group = RobotHub.RobotGroup(robotId);
        await hub.Clients.Group(group).SendAsync("RobotSessionUpdated", snapshot, cancellationToken);
        await hub.Clients.Group(RobotHub.LibrarianGroup).SendAsync("RobotSessionUpdated", snapshot, cancellationToken);
        if (session.ReportedActiveMapId is Guid mapId)
            await hub.Clients.Group(RobotHub.MapGroup(mapId)).SendAsync("RobotSessionUpdated", snapshot, cancellationToken);
    }

    private async Task PublishTelemetrySignalRAsync(
        Guid robotId,
        SessionState session,
        RobotTelemetryRequest telemetry,
        CancellationToken cancellationToken)
    {
        var payload = new
        {
            robotId,
            telemetry.Pose,
            telemetry.Twist,
            telemetry.Battery,
            localizationState = session.LocalizationState,
            telemetry.NavigationState,
            telemetry.ActiveGoalId,
            telemetry.PlannedPath,
            telemetry.MappingActive,
            telemetry.NavigationActive,
            telemetry.NavigationReady,
            activeMapId = session.ReportedActiveMapId,
            telemetry.IsCharging
        };

        await hub.Clients.Group(RobotHub.RobotGroup(robotId)).SendAsync("RobotTelemetryUpdated", payload, cancellationToken);
        if (session.ReportedActiveMapId is Guid mapId)
            await hub.Clients.Group(RobotHub.MapGroup(mapId)).SendAsync("RobotTelemetryUpdated", payload, cancellationToken);
    }

    private static string NormalizeLocalizationState(string? state)
    {
        var normalized = state?.Trim().ToUpperInvariant();
        return RobotLocalizationStates.IsValid(normalized) ? normalized! : RobotLocalizationStates.Unlocalized;
    }

    private sealed class SessionState(Guid robotId)
    {
        public Guid RobotId { get; } = robotId;
        public SemaphoreSlim PersistLock { get; } = new(1, 1);
        public string ProvisioningState { get; set; } = RobotProvisioningStates.Registered;
        public string ConnectionState { get; set; } = RobotConnectionStates.Offline;
        public string LocalizationState { get; set; } = RobotLocalizationStates.Unlocalized;
        public Guid? DesiredActiveMapId { get; set; }
        public Guid? ReportedActiveMapId { get; set; }
        public bool HasSyncedConfig { get; set; }
        public bool NavigationReady { get; set; }
        public bool MappingActive { get; set; }
        public bool NavigationActive { get; set; }
        public bool IsCharging { get; set; }
        public double? BatteryPct { get; set; }
        public DateTime? LastSeenAtUtc { get; set; }
        public RobotTelemetryRequest? LatestTelemetry { get; set; }
        public RobotEffectiveParams? EffectiveParams { get; set; }

        public string? LastPersistedConnectionState { get; set; }
        public string? LastPersistedLocalizationState { get; set; }
        public Guid? LastPersistedReportedMapId { get; set; }
        public DateTime LastPersistedAtUtc { get; set; } = DateTime.MinValue;

        public RobotSessionSnapshot ToSnapshot() => new(
            RobotId,
            ProvisioningState,
            ConnectionState,
            LocalizationState,
            DesiredActiveMapId,
            ReportedActiveMapId,
            HasSyncedConfig,
            NavigationReady,
            MappingActive,
            NavigationActive,
            IsCharging,
            BatteryPct,
            LastSeenAtUtc,
            LatestTelemetry,
            EffectiveParams);
    }
}
