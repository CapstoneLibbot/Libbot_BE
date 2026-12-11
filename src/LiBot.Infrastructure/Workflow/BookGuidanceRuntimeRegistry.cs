using System.Collections.Concurrent;

namespace LiBot.Infrastructure.Workflow;

public sealed class BookGuidanceRuntimeRegistry
{
    private readonly ConcurrentDictionary<string, string> _runtimeByExecution = new(StringComparer.Ordinal);

    public void Register(string jobId, string execution_mode) =>
        _runtimeByExecution[jobId] = execution_mode;

    public bool TryGetRuntime(string jobId, out string execution_mode) =>
        _runtimeByExecution.TryGetValue(jobId, out execution_mode!);
}

public sealed class BookGuidanceExecutionNotFoundException(string jobId)
    : Exception($"Book guidance execution '{jobId}' was not found or has expired.");

