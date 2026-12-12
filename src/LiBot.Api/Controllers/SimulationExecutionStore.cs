using System.Collections.Concurrent;
using System.Text.Json;

namespace LiBot.Api.Controllers;

/// <summary>
/// Process-local execution state for Gazebo runs. SIM step events stay in memory;
/// direct guidance runs may persist their final job summary without creating JobEvents.
/// </summary>
internal static class SimulationExecutionStore
{
    private static readonly ConcurrentDictionary<Guid, Entry> Entries = new();

    public static void TryStoreInitialContext(Guid jobId, string? initialContext)
    {
        if (jobId == Guid.Empty) return;
        var entry = Entries.GetOrAdd(jobId, _ => new Entry());
        lock (entry.Sync) entry.InitialContext = initialContext;
    }

    public static bool TryGetInitialContext(Guid jobId, out string? initialContext)
    {
        if (Entries.TryGetValue(jobId, out var entry))
        {
            lock (entry.Sync)
            {
                initialContext = entry.InitialContext;
                return true;
            }
        }

        initialContext = null;
        return false;
    }

    public static bool TryStart(Guid jobId, string execution_mode, object state,
        bool persistJobStatus = false)
    {
        var entry = Entries.GetOrAdd(jobId, _ => new Entry());
        lock (entry.Sync)
        {
            if (IsActive(entry.Status)) return false;
            entry.ExecutionMode = execution_mode;
            entry.Status = "ACCEPTED";
            entry.CurrentState = Serialize(state);
            entry.PersistJobStatus = persistJobStatus;
            entry.Events.Clear();
            SimulationWorkflowDataStore.Reset(jobId);
            return true;
        }
    }

    public static bool TryGet(Guid jobId, out Snapshot snapshot)
    {
        if (!Entries.TryGetValue(jobId, out var entry))
        {
            snapshot = default!;
            return false;
        }

        lock (entry.Sync)
        {
            snapshot = new Snapshot(
                entry.ExecutionMode,
                Parse(entry.CurrentState),
                entry.Events.Select(Parse).ToArray(),
                entry.Status,
                entry.PersistJobStatus);
            return true;
        }
    }

    public static bool TryUpdate(Guid jobId, object state, bool recordEvent = false)
    {
        if (!Entries.TryGetValue(jobId, out var entry)) return false;
        lock (entry.Sync)
        {
            if (IsTerminal(entry.Status)) return false;
            var json = Serialize(state);
            var status = ReadStatus(json);
            if (string.IsNullOrWhiteSpace(status)) return false;
            if (entry.Status == "REPORT_PENDING" && status is not ("REPORT_PENDING" or "SUCCEEDED" or "COMPLETED" or "FAILED" or "CANCELLED"))
                return false;
            entry.Status = status;
            entry.CurrentState = json;
            if (recordEvent) entry.Events.Add(json);
            return true;
        }
    }

    public static bool TryGetRuntime(Guid jobId, out string execution_mode)
    {
        if (Entries.TryGetValue(jobId, out var entry))
        {
            lock (entry.Sync)
            {
                execution_mode = entry.ExecutionMode;
                return entry.Status != "QUEUED";
            }
        }

        execution_mode = string.Empty;
        return false;
    }

    public static IReadOnlyList<Guid> PendingInventoryReports() => Entries.Keys.Where(id =>
        TryGet(id, out var snapshot) && snapshot.Status == "REPORT_PENDING").ToArray();

    private static bool IsActive(string? status) =>
        status is "ACCEPTED" or "RUNNING" or "WAITING" or "STEP_COMPLETED" or "STEP_FAILED" or "CANCEL_REQUESTED" or "REPORT_PENDING";

    private static bool IsTerminal(string? status) =>
        status is "SUCCEEDED" or "COMPLETED" or "FAILED" or "CANCELLED";

    private static string Serialize(object state) => JsonSerializer.Serialize(state);

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string? ReadStatus(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("status", out var status)
            ? status.GetString()?.ToUpperInvariant()
            : null;
    }

    private sealed class Entry
    {
        public object Sync { get; } = new();
        public string ExecutionMode { get; set; } = "sim";
        public string Status { get; set; } = "QUEUED";
        public string CurrentState { get; set; } = "{}";
        public string? InitialContext { get; set; }
        public bool PersistJobStatus { get; set; }
        public List<string> Events { get; } = [];
    }

    internal sealed record Snapshot(
        string ExecutionMode,
        JsonElement CurrentState,
        IReadOnlyList<JsonElement> Events,
        string Status,
        bool PersistJobStatus);
}
