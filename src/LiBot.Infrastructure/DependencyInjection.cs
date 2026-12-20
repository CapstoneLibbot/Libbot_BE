using LiBot.Application.Interfaces;
using LiBot.Application.BookLending.Ports;
using LiBot.Application.Services.Robot;
using LiBot.Application.Services.Workflow;
using LiBot.Application.Workflow.BookGuidance;
using LiBot.Application.Workflow.FacilityGuidance;
using LiBot.Infrastructure.BackgroundJobs;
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
        services.AddScoped<IAuthSessionService, AuthSessionService>();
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
        services.AddScoped<IWorkflowDataRepository, WorkflowDataRepository>();
        services.AddScoped<IWorkflowReportsRepository, WorkflowReportsRepository>();
        services.AddSingleton<IPatrolEvidenceStorage, S3CompatiblePatrolEvidenceStorage>();
        services.AddScoped<IInventoryWorkflowRepository, InventoryWorkflowRepository>();
        services.AddScoped<IInventoryWorkflowService, InventoryWorkflowService>();
        services.AddScoped<IWorkflowRepository, WorkflowRepository>();
        services.AddScoped<IRobotModelRepository, RobotModelRepository>();
        services.AddScoped<IRobotManagementRepository, RobotManagementRepository>();
        services.AddScoped<IMobileRepository, MobileRepository>();
        services.AddOptions<RobotMqttOptions>()
            .Bind(configuration.GetSection(RobotMqttOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.Host)
                && options.Port is >= 1 and <= 65535
                && options.ReconnectDelaySeconds is >= 1 and <= 60
                && options.CommandTimeoutSeconds is >= 1 and <= RobotMqttOptions.MaximumCommandTimeoutSeconds,
                "RobotMqtt host, port, and timeouts must be valid.")
            .ValidateOnStart();
        services.AddSingleton<IRobotCameraStreamService, RobotCameraStreamService>();
        services.AddSingleton<RobotMqttClient>();
        services.AddSingleton<IRobotCommandClient, RobotCommandClient>();
        services.AddHostedService(provider => provider.GetRequiredService<RobotMqttClient>());
        services.AddSingleton<BookGuidanceRuntimeRegistry>();
        services.AddSingleton<FacilityGuidanceRuntimeRegistry>();
        services.AddScoped<IBookGuidanceService, BookGuidanceService>();
        services.AddScoped<IFacilityGuidanceService, FacilityGuidanceService>();
        services.AddScoped<IWorkflowDocumentRepository, WorkflowDocumentRepository>();
        services.AddSingleton<RobotRuntimeService>();
        services.AddSingleton<IRobotRuntimeService>(provider => provider.GetRequiredService<RobotRuntimeService>());
        services.AddHostedService(provider => provider.GetRequiredService<RobotRuntimeService>());
        services.AddHostedService<JobTimeoutMonitor>();

        return services;
    }
}
