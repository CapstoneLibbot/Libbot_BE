using System.Threading.Channels;
using LiBot.Api.Controllers;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace LiBot.Api.Services;

/// <summary>Starts at most one compatible queued job after the previous callback has returned.</summary>
public sealed class PendingJobDispatcher(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<PendingJobDispatcher> logger) : BackgroundService, IPendingJobDispatcher
{
    private readonly Channel<DispatchRequest> requests = Channel.CreateUnbounded<DispatchRequest>(
        new UnboundedChannelOptions { SingleReader = true });

    public void RequestDispatch(Guid robotId, string executionMode, string backendBaseUrl) =>
        requests.Writer.TryWrite(new DispatchRequest(robotId, executionMode, backendBaseUrl));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in requests.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                // A robot may be waiting for the completion response before releasing its executor.
                await Task.Delay(TimeSpan.FromSeconds(request.Attempt == 0 ? 1 : 5), stoppingToken);
                await DispatchAsync(request, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not dispatch the next job for robot {RobotId}.", request.RobotId);
            }
        }
    }

    private async Task DispatchAsync(DispatchRequest request, CancellationToken cancellationToken)
    {
        await JobController.StartGate.WaitAsync(cancellationToken);
        try
        {
            using var scope = scopes.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<IJobDataService>();
            var jobs = await data.GetNonTerminalJobsAsync(request.ExecutionMode, cancellationToken);
            var matching = jobs.Where(job => job.RobotId == request.RobotId).ToArray();
            if (matching.Any(job => job.Status == "Running")) return;
            if (request.ExecutionMode.Equals("sim", StringComparison.OrdinalIgnoreCase)
                && matching.Any(job => SimulationExecutionStore.TryGet(job.Id, out var run)
                    && run.Status is "ACCEPTED" or "RUNNING" or "WAITING" or "STEP_COMPLETED" or "STEP_FAILED" or "CANCEL_REQUESTED" or "REPORT_PENDING")) return;
            var next = SelectNextJob(matching, request.ExecutionMode);
            if (next is null) return;

            var configuredBaseUrl = configuration["LiBot:BackendBaseUrl"];
            if (!Uri.TryCreate(configuredBaseUrl, UriKind.Absolute, out var backendUrl)
                && !Uri.TryCreate(request.BackendBaseUrl, UriKind.Absolute, out backendUrl))
            {
                logger.LogWarning("Set LiBot:BackendBaseUrl before starting a job after execution recovery.");
                return;
            }
            var controller = ActivatorUtilities.CreateInstance<JobController>(scope.ServiceProvider);
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Scheme = backendUrl.Scheme;
            context.Request.Host = HostString.FromUriComponent(backendUrl.Authority);
            controller.ControllerContext = new ControllerContext { HttpContext = context };
            var result = await controller.StartCore(next.Id, new JobStartRequest(ExecutionMode: request.ExecutionMode), cancellationToken);
            if (result is not AcceptedResult)
            {
                logger.LogWarning("Automatic start for queued job {JobId} was not accepted ({Result}); queue remains waiting.",
                    next.Id, result.GetType().Name);
                // Retry transient preflight conflicts while the selected job is still pending.
                // A failed or already-dispatched job is never started again here.
                if (request.Attempt < 5 && next.Status == "Pending"
                    && (!request.ExecutionMode.Equals("sim", StringComparison.OrdinalIgnoreCase)
                        || !SimulationExecutionStore.TryGet(next.Id, out _)))
                    requests.Writer.TryWrite(request with { Attempt = request.Attempt + 1 });
            }
        }
        finally { JobController.StartGate.Release(); }
    }

    internal static LiBot.Domain.Job.Job? SelectNextJob(IEnumerable<LiBot.Domain.Job.Job> jobs, string executionMode) =>
        jobs.Where(job => job.Status == "Pending"
                && (!executionMode.Equals("sim", StringComparison.OrdinalIgnoreCase)
                    || !SimulationExecutionStore.TryGet(job.Id, out _)))
            .OrderByDescending(job => job.Priority switch { 1 => 1, 3 => 3, >= 4 => 4, _ => 2 })
            .ThenBy(job => job.CreatedAtUtc).ThenBy(job => job.Id)
            .FirstOrDefault();

    private sealed record DispatchRequest(Guid RobotId, string ExecutionMode, string BackendBaseUrl, int Attempt = 0);
}
