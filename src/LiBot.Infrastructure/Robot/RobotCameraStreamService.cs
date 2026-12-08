using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LiBot.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LiBot.Infrastructure.Robot;

/// <summary>Distributes MQTT-pushed JPEG frames to HTTP MJPEG viewers and toggles robot streaming on demand.</summary>
public sealed class RobotCameraStreamService(
    IServiceProvider serviceProvider,
    ILogger<RobotCameraStreamService> logger) : IRobotCameraStreamService
{
    private readonly ConcurrentDictionary<string, RuntimeStreamState> _runtimes = new(StringComparer.OrdinalIgnoreCase);

    public void PublishFrame(string runtimeId, ReadOnlyMemory<byte> jpegBytes)
    {
        if (jpegBytes.IsEmpty) return;
        if (!_runtimes.TryGetValue(runtimeId, out var state)) return;
        state.LastFrame = jpegBytes;
        state.LastFrameUtc = DateTimeOffset.UtcNow;
        foreach (var subscriber in state.Subscribers.Values)
        {
            subscriber.Writer.TryWrite(jpegBytes);
        }
    }

    public void EnsureStreamingIfNeeded(string runtimeId)
    {
        if (_runtimes.TryGetValue(runtimeId, out var state) && !state.Subscribers.IsEmpty)
            _ = SendStreamToggleAsync(runtimeId, start: true);
    }

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> SubscribeAsync(
        string runtimeId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var state = _runtimes.GetOrAdd(runtimeId, _ => new RuntimeStreamState());
        var subscriptionId = Guid.NewGuid();
        var channel = Channel.CreateBounded<ReadOnlyMemory<byte>>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        bool shouldStart = false;
        lock (state.CountLock)
        {
            state.Subscribers[subscriptionId] = channel;
            if (state.Subscribers.Count == 1
                || DateTimeOffset.UtcNow - state.LastFrameUtc > TimeSpan.FromSeconds(3))
                shouldStart = true;
        }

        if (shouldStart)
            _ = SendStreamToggleAsync(runtimeId, start: true);

        if (!state.LastFrame.IsEmpty)
            channel.Writer.TryWrite(state.LastFrame);

        try
        {
            await foreach (var frame in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return frame;
            }
        }
        finally
        {
            channel.Writer.TryComplete();
            bool shouldStop = false;
            lock (state.CountLock)
            {
                state.Subscribers.TryRemove(subscriptionId, out _);
                if (state.Subscribers.IsEmpty)
                {
                    shouldStop = true;
                    state.LastFrame = ReadOnlyMemory<byte>.Empty;
                }
            }

            if (shouldStop)
                _ = SendStreamToggleAsync(runtimeId, start: false);
        }
    }

    private async Task SendStreamToggleAsync(string runtimeId, bool start)
    {
        try
        {
            var commands = serviceProvider.GetRequiredService<IRobotCommandClient>();
            object payload = start
                ? new { command = "start_camera_stream", fps = 10 }
                : new { command = "stop_camera_stream" };
            await commands.SendAsync(runtimeId, payload, CancellationToken.None, TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not send {Action} to runtime {RuntimeId}.",
                start ? "start_camera_stream" : "stop_camera_stream", runtimeId);
        }
    }

    private sealed class RuntimeStreamState
    {
        public object CountLock { get; } = new();
        public ConcurrentDictionary<Guid, Channel<ReadOnlyMemory<byte>>> Subscribers { get; } = new();
        public ReadOnlyMemory<byte> LastFrame { get; set; } = ReadOnlyMemory<byte>.Empty;
        public DateTimeOffset LastFrameUtc { get; set; } = DateTimeOffset.MinValue;
    }
}
