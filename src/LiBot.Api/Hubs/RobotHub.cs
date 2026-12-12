using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Authorization;

namespace LiBot.Api.Hubs;

public class RobotHub : Hub
{
    public const string LibrarianGroup = "librarians";

    public static string RuntimeGroup(string execution_mode) => $"runtime:{execution_mode.ToLowerInvariant()}";

    public Task SubscribeLibrarian() => Groups.AddToGroupAsync(Context.ConnectionId, LibrarianGroup);

    public Task UnsubscribeLibrarian() => Groups.RemoveFromGroupAsync(Context.ConnectionId, LibrarianGroup);

    public Task SubscribeRuntime(string execution_mode) =>
        Groups.AddToGroupAsync(Context.ConnectionId, RuntimeGroup(execution_mode));

    public Task UnsubscribeRuntime(string execution_mode) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, RuntimeGroup(execution_mode));

    [Authorize]
    public async Task SendHeartbeat(string robotId, string status)
    {
        await Clients.All.SendAsync("ReceiveHeartbeat", robotId, status, DateTime.UtcNow);
    }
}
