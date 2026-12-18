using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography.X509Certificates;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Services.Robot;
using MQTTnet;
using MQTTnet.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LiBot.Infrastructure.Robot;

public sealed class RobotMqttClient : BackgroundService, IRobotCommandClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly RobotMqttOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IRobotCameraStreamService _cameraStream;
    private readonly ILogger<RobotMqttClient> _logger;
    private readonly IMqttClient _client;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonDocument>> _pendingCommands = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<RobotMqttRpcResult>>> _rpcRequests = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _rpcRequestOrder = new();
    private readonly SemaphoreSlim _publishLock = new(1, 1);

    public RobotMqttClient(
        IOptions<RobotMqttOptions> options,
        IServiceScopeFactory scopeFactory,
        IRobotCameraStreamService cameraStream,
        ILogger<RobotMqttClient> logger)
    {
        _options = options.Value;
        _scopeFactory = scopeFactory;
        _cameraStream = cameraStream;
        _logger = logger;
        _client = new MqttClientFactory().CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += HandleMessageAsync;
    }

    public async Task<JsonDocument> SendAsync<TRequest>(
        string runtimeId,
        TRequest request,
        CancellationToken cancellationToken = default,
        TimeSpan? responseTimeout = null)
    {
        ValidateRuntimeId(runtimeId);
        var timeout = responseTimeout ?? TimeSpan.FromSeconds(_options.CommandTimeoutSeconds);
        var correlationId = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<JsonDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingCommands.TryAdd(correlationId, completion))
            throw new InvalidOperationException("Could not reserve an MQTT command correlation id.");

        try
        {
            await WaitUntilConnectedAsync(timeout, cancellationToken);
            var envelope = new
            {
                messageId = correlationId,
                correlationId,
                operation = "command",
                sentAtUtc = DateTimeOffset.UtcNow,
                expiresAtUtc = DateTimeOffset.UtcNow.Add(timeout),
                payload = request
            };
            await PublishAsync(
                RobotMqttTopics.BackendCommand(runtimeId),
                JsonSerializer.Serialize(envelope, JsonOptions),
                MqttQualityOfServiceLevel.AtLeastOnce,
                retain: false,
                cancellationToken);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout);
            try
            {
                return await completion.Task.WaitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Robot '{runtimeId}' did not reply to MQTT command {correlationId} before timeout.");
            }
        }
        finally
        {
            _pendingCommands.TryRemove(correlationId, out _);
        }
    }

    public async Task PublishCommandAsync<TPayload>(
        Guid robotId,
        string commandType,
        TPayload payload,
        int ttlSeconds = 30,
        CancellationToken cancellationToken = default)
    {
        if (robotId == Guid.Empty)
            throw new ArgumentException("Robot id is required.", nameof(robotId));

        var timeout = TimeSpan.FromSeconds(Math.Clamp(ttlSeconds, 1, 300));
        await WaitUntilConnectedAsync(TimeSpan.FromSeconds(Math.Min(5, _options.CommandTimeoutSeconds)), cancellationToken);
        var correlationId = Guid.NewGuid().ToString("N");
        var envelope = new
        {
            messageId = correlationId,
            correlationId,
            operation = commandType,
            command = commandType,
            ttl_seconds = ttlSeconds,
            sentAtUtc = DateTimeOffset.UtcNow,
            expiresAtUtc = DateTimeOffset.UtcNow.Add(timeout),
            payload
        };

        await PublishAsync(
            RobotMqttTopics.BackendCommand(robotId.ToString("D")),
            JsonSerializer.Serialize(envelope, JsonOptions),
            MqttQualityOfServiceLevel.AtLeastOnce,
            retain: false,
            cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var clientOptions = new MqttClientOptionsBuilder()
            .WithClientId(_options.ClientId)
            .WithTcpServer(_options.Host, _options.Port)
            .WithCredentials(_options.Username, _options.Password)
            .WithCleanSession(true)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30));
        if (_options.UseTls)
        {
            if (!string.IsNullOrWhiteSpace(_options.CaCertificatePath)
                && File.Exists(_options.CaCertificatePath))
            {
                var trustChain = new X509Certificate2Collection();
                trustChain.ImportFromPem(File.ReadAllText(_options.CaCertificatePath));
                clientOptions.WithTlsOptions(new MqttClientTlsOptionsBuilder().WithTrustChain(trustChain).Build());
            }
            else
            {
                clientOptions.WithTlsOptions(tls => tls.UseTls());
            }
        }
        var builtOptions = clientOptions.Build();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!_client.IsConnected)
                {
                    await _client.ConnectAsync(builtOptions, stoppingToken);
                    await _client.SubscribeAsync(
                        new MqttTopicFilterBuilder()
                            .WithTopic($"{RobotMqttTopics.Root}/robots/+/robot/#")
                            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                            .Build(),
                        stoppingToken);
                    await _client.SubscribeAsync(
                        new MqttTopicFilterBuilder()
                            .WithTopic($"{RobotMqttTopics.Root}/+/robot/#")
                            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                            .Build(),
                        stoppingToken);
                    _logger.LogInformation("Connected to MQTT broker {Host}:{Port}.", _options.Host, _options.Port);
                }

                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "MQTT connection failed; retrying in {DelaySeconds}s.", _options.ReconnectDelaySeconds);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _options.ReconnectDelaySeconds)), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        if (_client.IsConnected)
        {
            try { await _client.DisconnectAsync(); }
            catch (Exception exception) { _logger.LogDebug(exception, "MQTT disconnect during shutdown failed."); }
        }
    }

    private async Task HandleMessageAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        var topicParts = args.ApplicationMessage.Topic.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string runtimeId;
        string channel;

        if (topicParts.Length == 6 && topicParts[0] == "libot" && topicParts[1] == "v1" && topicParts[2] == "robots")
        {
            if (!Guid.TryParse(topicParts[3], out var parsedRobotId)) return;
            runtimeId = parsedRobotId.ToString("D");
            channel = topicParts[4] + "/" + topicParts[5];
        }
        else if (topicParts.Length == 5 && topicParts[0] == "libot" && topicParts[1] == "v1")
        {
            runtimeId = topicParts[2].ToLowerInvariant();
            if (runtimeId != RobotRuntimeIds.Default) return;
            channel = topicParts[3] + "/" + topicParts[4];
        }
        else
        {
            return;
        }

        if (channel == "robot/camera")
        {
            var payloadSequence = args.ApplicationMessage.Payload;
            if (!payloadSequence.IsEmpty)
            {
                var buffer = new byte[payloadSequence.Length];
                System.Buffers.BuffersExtensions.CopyTo(payloadSequence, buffer);
                _cameraStream.PublishFrame(runtimeId, buffer);
            }
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(args.ApplicationMessage.Payload);
            var root = document.RootElement;
            var operation = root.TryGetProperty("operation", out var operationValue)
                ? operationValue.GetString() ?? string.Empty
                : string.Empty;
            var payload = root.TryGetProperty("payload", out var payloadValue)
                ? payloadValue
                : default;

            switch (channel)
            {
                case "robot/command-reply":
                    CompleteCommand(root);
                    break;
                case "robot/telemetry":
                    await UpdateTelemetryAsync(runtimeId, payload);
                    break;
                case "robot/map":
                    await UpdateMapAsync(runtimeId, payload);
                    break;
                case "robot/rpc-request":
                    await DispatchRpcAsync(runtimeId, root, operation, payload);
                    break;
                case "robot/event":
                    await DispatchRpcAsync(runtimeId, root, operation, payload);
                    break;
                case "robot/status":
                    var statusText = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("status", out var ps)
                        ? ps.GetString()
                        : root.TryGetProperty("status", out var rs) ? rs.GetString() : null;
                    _logger.LogInformation("Robot runtime {RuntimeId} status: {Status}.", runtimeId, statusText ?? payload.ToString());
                    if (Guid.TryParse(runtimeId, out var statusRobotId))
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var registry = scope.ServiceProvider.GetService<IRobotSessionRegistry>();
                        if (registry is not null)
                            await registry.UpdateStatusAsync(statusRobotId, statusText ?? "offline", CancellationToken.None);
                    }
                    else if (string.Equals(statusText, "online", StringComparison.OrdinalIgnoreCase))
                    {
                        _cameraStream.EnsureStreamingIfNeeded(runtimeId);
                    }
                    break;
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not process MQTT message on {Topic}.", args.ApplicationMessage.Topic);
        }
    }

    private void CompleteCommand(JsonElement root)
    {
        if (!root.TryGetProperty("correlationId", out var correlation)
            || correlation.ValueKind != JsonValueKind.String
            || !_pendingCommands.TryGetValue(correlation.GetString()!, out var completion)) return;

        var succeeded = !root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.False;
        if (!succeeded)
        {
            var error = root.TryGetProperty("error", out var errorValue) ? errorValue.GetString() : null;
            completion.TrySetResult(JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                status = "error",
                message = error ?? "Robot rejected the MQTT command."
            }, JsonOptions)));
            return;
        }

        var payload = root.TryGetProperty("payload", out var payloadValue)
            ? payloadValue.GetRawText()
            : "{}";
        completion.TrySetResult(JsonDocument.Parse(payload));
    }

    private async Task UpdateTelemetryAsync(string runtimeId, JsonElement payload)
    {
        var telemetry = payload.Deserialize<RobotTelemetryRequest>(JsonOptions);
        if (telemetry is null) return;
        using var scope = _scopeFactory.CreateScope();

        if (Guid.TryParse(runtimeId, out var robotId))
        {
            var registry = scope.ServiceProvider.GetService<IRobotSessionRegistry>();
            if (registry is not null)
            {
                await registry.UpdateTelemetryAsync(robotId, telemetry, CancellationToken.None);
                return;
            }
        }

        var runtimes = scope.ServiceProvider.GetRequiredService<IRobotRuntimeService>();
        await runtimes.UpdateTelemetryAsync(runtimeId, telemetry, CancellationToken.None);
        foreach (var handler in scope.ServiceProvider.GetServices<IRobotTelemetryUpdatedHandler>())
            await handler.OnTelemetryUpdatedAsync(runtimeId, telemetry);
    }

    private async Task UpdateMapAsync(string runtimeId, JsonElement payload)
    {
        var map = payload.Deserialize<OccupancyGridDto>(JsonOptions);
        if (map is null) return;
        using var scope = _scopeFactory.CreateScope();
        var runtimes = scope.ServiceProvider.GetRequiredService<IRobotRuntimeService>();
        await runtimes.UpdateMapAsync(runtimeId, map, CancellationToken.None);
    }

    private async Task DispatchRpcAsync(string runtimeId, JsonElement root, string operation, JsonElement payload)
    {
        var correlationId = root.TryGetProperty("correlationId", out var correlation)
            ? correlation.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(correlationId) || string.IsNullOrWhiteSpace(operation)) return;

        RobotMqttRpcResult result;
        if (root.TryGetProperty("expiresAtUtc", out var expiresValue)
            && (expiresValue.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(expiresValue.GetString(), out var expiresAt)
                || expiresAt <= DateTimeOffset.UtcNow))
        {
            result = new RobotMqttRpcResult(408, null, "Robot RPC expired before processing.");
        }
        else
        {
            var messageId = root.TryGetProperty("messageId", out var messageIdValue)
                ? messageIdValue.GetString()
                : null;
            var cacheKey = $"{runtimeId}:{messageId ?? correlationId}";
            var candidate = new Lazy<Task<RobotMqttRpcResult>>(
                () => DispatchOperationAsync(runtimeId, operation, payload),
                LazyThreadSafetyMode.ExecutionAndPublication);
            var cached = _rpcRequests.GetOrAdd(cacheKey, candidate);
            if (ReferenceEquals(candidate, cached))
            {
                _rpcRequestOrder.Enqueue(cacheKey);
                TrimRpcRequestCache();
            }

            try
            {
                result = await cached.Value;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "MQTT RPC {Operation} failed for runtime {RuntimeId}.", operation, runtimeId);
                result = new RobotMqttRpcResult(500, null, "Backend could not process the robot request.");
            }
        }

        var reply = new
        {
            messageId = Guid.NewGuid().ToString("N"),
            correlationId,
            operation,
            sentAtUtc = DateTimeOffset.UtcNow,
            success = result.Succeeded,
            statusCode = result.StatusCode,
            payload = result.Payload,
            error = result.Error
        };
        await PublishAsync(
            RobotMqttTopics.BackendRpcReply(runtimeId),
            JsonSerializer.Serialize(reply, JsonOptions),
            MqttQualityOfServiceLevel.AtLeastOnce,
            retain: false,
            CancellationToken.None);
    }

    private async Task<RobotMqttRpcResult> DispatchOperationAsync(
        string runtimeId,
        string operation,
        JsonElement payload)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dispatcher = scope.ServiceProvider.GetRequiredService<IRobotMqttRpcDispatcher>();
            return await dispatcher.DispatchAsync(runtimeId, operation, payload, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "MQTT RPC {Operation} failed for runtime {RuntimeId}.", operation, runtimeId);
            return new RobotMqttRpcResult(500, null, "Backend could not process the robot request.");
        }
    }

    private void TrimRpcRequestCache()
    {
        while (_rpcRequests.Count > 1024 && _rpcRequestOrder.TryDequeue(out var oldestKey))
        {
            if (!_rpcRequests.TryGetValue(oldestKey, out var oldest)) continue;
            if (!oldest.IsValueCreated || !oldest.Value.IsCompleted)
            {
                _rpcRequestOrder.Enqueue(oldestKey);
                return;
            }
            _rpcRequests.TryRemove(oldestKey, out _);
        }
    }

    private async Task WaitUntilConnectedAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        try
        {
            while (!_client.IsConnected)
                await Task.Delay(100, linked.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("MQTT broker is unavailable.");
        }
    }

    private async Task PublishAsync(
        string topic,
        string payload,
        MqttQualityOfServiceLevel qos,
        bool retain,
        CancellationToken cancellationToken)
    {
        await _publishLock.WaitAsync(cancellationToken);
        try
        {
            if (!_client.IsConnected) throw new InvalidOperationException("MQTT broker is disconnected.");
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(Encoding.UTF8.GetBytes(payload))
                .WithQualityOfServiceLevel(qos)
                .WithRetainFlag(retain)
                .Build();
            await _client.PublishAsync(message, cancellationToken);
        }
        finally
        {
            _publishLock.Release();
        }
    }

    private static void ValidateRuntimeId(string runtimeId)
    {
        if (!string.Equals(runtimeId, RobotRuntimeIds.Default, StringComparison.Ordinal))
            throw new ArgumentException($"Runtime id must be '{RobotRuntimeIds.Default}'.", nameof(runtimeId));
    }
}
