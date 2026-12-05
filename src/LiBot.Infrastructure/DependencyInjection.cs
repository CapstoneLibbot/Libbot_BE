using LiBot.Application.Interfaces;
using LiBot.Application.BookLending.Ports;
using LiBot.Application.Robot;
using LiBot.Application.Services.Robot;
using LiBot.Application.Services.Workflow;
using LiBot.Application.Workflow.BookGuidance;
using LiBot.Application.Workflow.FacilityGuidance;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Repositories;
using LiBot.Infrastructure.Robot;
using LiBot.Infrastructure.RobotRuntime;
using LiBot.Infrastructure.Services;
using LiBot.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Identity;

namespace LiBot.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("LiBot")
            ?? throw new InvalidOperationException("Connection string 'LiBot' was not configured.");

        services.AddDbContext<LiBotDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IPasswordHasher<LiBot.Domain.Identity.User>, PasswordHasher<LiBot.Domain.Identity.User>>();
        services.AddScoped<IAuthenticationService, AuthenticationService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped(typeof(IGenericRepository<>), typeof(EfGenericRepository<>));
        services.AddScoped(typeof(ILibraryResourceRepository<>), typeof(EfLibraryResourceRepository<>));
        services.AddScoped<IAisleRepository, AisleRepository>();
        services.AddScoped<IBookRepository, BookRepository>();
        services.AddScoped<IBookItemRepository, BookItemRepository>();
        services.AddScoped<IBookLendingRepository, BookLendingRepository>();
        services.AddScoped<IEndpointRepository, EndpointRepository>();
        services.AddScoped<IFloorRepository, FloorRepository>();
        services.AddScoped<IShelfRepository, ShelfRepository>();
        services.AddScoped<IZoneRepository, ZoneRepository>();
        services.AddScoped<IBookGuidanceRepository, BookGuidanceRepository>();
        services.AddScoped<IFacilityGuidanceRepository, FacilityGuidanceRepository>();
        services.AddScoped<IGuidanceWorkflowRepository, GuidanceWorkflowRepository>();
        services.AddScoped<ILibraryMapRepository, LibraryMapRepository>();
        services.AddScoped<ILibraryMapService, LibraryMapService>();
        services.AddScoped<IJobDataRepository, JobDataRepository>();
        services.AddScoped<IRobotTaskRepository, RobotTaskRepository>();
        services.AddScoped<IWorkflowDataRepository, WorkflowDataRepository>();
        services.AddSingleton<IPatrolEvidenceStorage, S3CompatiblePatrolEvidenceStorage>();
        services.AddScoped<IInventoryWorkflowRepository, InventoryWorkflowRepository>();
        services.AddScoped<IInventoryWorkflowService, InventoryWorkflowService>();
        services.AddScoped<IWorkflowRepository, WorkflowRepository>();
        services.AddOptions<LiBotTcpOptions>()
            .Bind(configuration.GetSection(LiBotTcpOptions.SectionName))
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.Host)
                    && Uri.CheckHostName(options.Host) != UriHostNameType.Unknown
                    && options.Port is >= 1 and <= 65535
                    && options.ConnectTimeoutSeconds is >= 1 and <= LiBotTcpOptions.MaximumTimeoutSeconds
                    && options.ResponseTimeoutSeconds is >= 1 and <= LiBotTcpOptions.MaximumTimeoutSeconds
                    && options.RuntimeEndpoints.ContainsKey("real")
                    && options.RuntimeEndpoints.All(item =>
                        !string.IsNullOrWhiteSpace(item.Key)
                        && !string.IsNullOrWhiteSpace(item.Value.Host)
                        && Uri.CheckHostName(item.Value.Host) != UriHostNameType.Unknown
                        && item.Value.Port is >= 1 and <= 65535),
                "LiBot host, port, timeouts, and runtime endpoints must be configured in the BE .env file.")
            .ValidateOnStart();
        services.AddSingleton<ILiBotTcpClient, LiBotTcpClient>();
        services.AddSingleton<BookGuidanceRuntimeRegistry>();
        services.AddSingleton<FacilityGuidanceRuntimeRegistry>();
        services.AddScoped<IBookGuidanceService, BookGuidanceService>();
        services.AddScoped<IFacilityGuidanceService, FacilityGuidanceService>();
        services.AddScoped<IWorkflowDocumentRepository, WorkflowDocumentRepository>();
        services.AddSingleton<RobotRuntimeService>();
        services.AddSingleton<IRobotRuntimeService>(provider => provider.GetRequiredService<RobotRuntimeService>());
        services.AddHostedService(provider => provider.GetRequiredService<RobotRuntimeService>());

        return services;
    }
}
