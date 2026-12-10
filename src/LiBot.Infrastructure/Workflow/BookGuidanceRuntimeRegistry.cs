using System.Collections.Concurrent;

namespace LiBot.Infrastructure.Workflow;

public sealed class BookGuidanceRuntimeRegistry
{
    private readonly ConcurrentDictionary<string, string> _runtimeByExecution = new(StringComparer.Ordinal);

    public void Register(string jobId, string runtimeId) =>
        _runtimeByExecution[jobId] = runtimeId;

    public bool TryGetRuntime(string jobId, out string runtimeId) =>
        _runtimeByExecution.TryGetValue(jobId, out runtimeId!);
}

public sealed class BookGuidanceExecutionNotFoundException(string jobId)
    : Exception($"Book guidance execution '{jobId}' was not found or has expired.");

