namespace LiBot.Application.Interfaces;

/// <summary>Manages live JPEG camera frames pushed by robot runtimes over MQTT.</summary>
public interface IRobotCameraStreamService
{
    /// <summary>Publishes the latest JPEG frame for a runtime to all active stream viewers.</summary>
    void PublishFrame(string execution_mode, ReadOnlyMemory<byte> jpegBytes);

    /// <summary>Subscribes to live JPEG frames for a runtime and triggers on-demand streaming on the robot.</summary>
    IAsyncEnumerable<ReadOnlyMemory<byte>> SubscribeAsync(string execution_mode, CancellationToken cancellationToken);

    /// <summary>Re-sends start_camera_stream if viewers are currently subscribed (e.g. after robot reconnect).</summary>
    void EnsureStreamingIfNeeded(string execution_mode);
}
