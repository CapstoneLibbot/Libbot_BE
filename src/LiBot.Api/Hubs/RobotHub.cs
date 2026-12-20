using LiBot.Api.Authentication;
using LiBot.Api.Services;
using LiBot.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace LiBot.Api.Hubs;

[Authorize]
public class RobotHub(
    IRobotSessionRegistry sessions,
    IRobotCommandClient commandClient) : Hub
{
    public const string LibrarianGroup = "librarians";

    public static string RuntimeGroup(string execution_mode) => $"runtime:{execution_mode.ToLowerInvariant()}";
    public static string RobotGroup(Guid robotId) => $"robot:{robotId:D}";
    public static string MapGroup(Guid mapId) => $"map:{mapId:D}";

    public Task SubscribeLibrarian() => Groups.AddToGroupAsync(Context.ConnectionId, LibrarianGroup);

    public Task UnsubscribeLibrarian() => Groups.RemoveFromGroupAsync(Context.ConnectionId, LibrarianGroup);

    public Task SubscribeRuntime(string execution_mode) =>
        Groups.AddToGroupAsync(Context.ConnectionId, RuntimeGroup(execution_mode));

    public Task UnsubscribeRuntime(string execution_mode) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, RuntimeGroup(execution_mode));

    public Task SubscribeRobot(Guid robotId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, RobotGroup(robotId));

    public Task UnsubscribeRobot(Guid robotId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, RobotGroup(robotId));

    public Task SubscribeMap(Guid mapId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, MapGroup(mapId));

    public Task UnsubscribeMap(Guid mapId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, MapGroup(mapId));

    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task SendManualVelocity(Guid robotId, double linearX, double linearY, double angularZ)
    {
        var session = sessions.Get(robotId);
        if (session is null || session.ConnectionState != LiBot.Domain.Robot.RobotConnectionStates.Online)
            return;

        var maxLinear = session.EffectiveParams?.MaxLinearSpeed ?? 0.5;
        var maxAngular = session.EffectiveParams?.MaxAngularSpeed ?? 1.0;

        var clampedLx = Math.Clamp(double.IsFinite(linearX) ? linearX : 0.0, -maxLinear, maxLinear);
        var clampedLy = Math.Clamp(double.IsFinite(linearY) ? linearY : 0.0, -maxLinear, maxLinear);
        var clampedAz = Math.Clamp(double.IsFinite(angularZ) ? angularZ : 0.0, -maxAngular, maxAngular);

        await commandClient.PublishCommandAsync(
            robotId,
            "manual_velocity",
            new
            {
                linear_x = clampedLx,
                linear_y = clampedLy,
                angular_z = clampedAz
            },
            1,
            Context.ConnectionAborted);
    }

    [Authorize]
    public async Task SendHeartbeat(string robotId, string status)
    {
        await Clients.All.SendAsync("ReceiveHeartbeat", robotId, status, DateTime.UtcNow);
    }
}
