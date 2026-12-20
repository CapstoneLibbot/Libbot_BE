using LiBot.Api.Hubs;
using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Api.Middleware;
using LiBot.Api.Composition;
using LiBot.Api.Services;
using LiBot.Api.VoiceTools;
using LiBot.Api.Serialization;
using LiBot.Application.Models;
using LiBot.Application.Models.Authentication;
using LiBot.Application.Interfaces;
using LiBot.Application.Services.Robot;
using LiBot.Infrastructure;
using LiBot.Infrastructure.Persistence;
using LiBot.Infrastructure.Robot;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using ModelContextProtocol.AspNetCore;
using System.Security.Cryptography;
using System.Text;
using System.Security.Claims;

var dotEnvSettings = DotEnvLoader.Load();

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddInMemoryCollection(dotEnvSettings);

// The default Windows Event Log provider requires elevated permissions on some
// development machines. Keep application logs in the console so the API can
// start normally when it is run from a regular user account.
builder.Logging.ClearProviders();
builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
builder.Logging.AddConsole();

builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwtOptions.Key) || Encoding.UTF8.GetByteCount(jwtOptions.Key) < 32)
    throw new InvalidOperationException("Jwt:Key must be configured with at least 32 bytes.");
if (jwtOptions.ExpirationMinutes <= 0)
    throw new InvalidOperationException("Jwt:ExpirationMinutes must be greater than zero.");
if (jwtOptions.RefreshTokenExpirationDays <= 0)
    throw new InvalidOperationException("Jwt:RefreshTokenExpirationDays must be greater than zero.");

var jwtSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key));
var useLocalDevelopmentAuthentication = builder.Environment.IsDevelopment()
    && builder.Configuration.GetValue<bool>("Auth:DevelopmentBypass");
const string developmentOrBearerScheme = "DevelopmentOrBearer";
var authentication = builder.Services.AddAuthentication(
    useLocalDevelopmentAuthentication
        ? developmentOrBearerScheme
        : JwtBearerDefaults.AuthenticationScheme);
if (useLocalDevelopmentAuthentication)
{
    authentication.AddPolicyScheme(
        developmentOrBearerScheme,
        developmentOrBearerScheme,
        options =>
        {
            options.ForwardDefaultSelector = context =>
                context.Request.Headers.Authorization.ToString().StartsWith(
                    "Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? JwtBearerDefaults.AuthenticationScheme
                    : DevelopmentAuthenticationHandler.SchemeName;
        });
    authentication.AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions,
        DevelopmentAuthenticationHandler>(DevelopmentAuthenticationHandler.SchemeName, _ => { });
}

authentication.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = jwtSigningKey,
        ValidateIssuer = true,
        ValidIssuer = jwtOptions.Issuer,
        ValidateAudience = true,
        ValidAudience = jwtOptions.Audience,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero,
        RoleClaimType = ClaimTypes.Role,
        NameClaimType = ClaimTypes.Name
    };
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            if (!string.IsNullOrEmpty(accessToken)
                && context.HttpContext.Request.Path.StartsWithSegments(
                    "/robotHub",
                    StringComparison.OrdinalIgnoreCase))
            {
                context.Token = accessToken;
            }

            return Task.CompletedTask;
        }
    };
});
authentication.AddScheme<AuthenticationSchemeOptions, RobotHeaderAuthenticationHandler>(
    RobotHeaderAuthenticationHandler.SchemeName,
    _ => { });
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.AddPolicy(AuthPolicies.LibraryRead, policy => policy.RequireRole(
        AuthRoles.Reader, AuthRoles.Librarian, AuthRoles.Admin));
    options.AddPolicy(AuthPolicies.AdminOnly, policy => policy.RequireRole(AuthRoles.Admin));
    options.AddPolicy(AuthPolicies.LibraryManagement, policy => policy.RequireRole(
        AuthRoles.Librarian, AuthRoles.Admin));
    options.AddPolicy(AuthPolicies.Robot, policy => policy
        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, RobotHeaderAuthenticationHandler.SchemeName)
        .RequireRole(AuthRoles.Robot, AuthRoles.Admin));
    options.AddPolicy(AuthPolicies.Mobile, policy => policy.RequireRole(AuthRoles.Mobile, AuthRoles.Admin));
    options.AddPolicy(AuthPolicies.RobotOrLibrarian, policy => policy
        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, RobotHeaderAuthenticationHandler.SchemeName)
        .RequireRole(AuthRoles.Robot, AuthRoles.Librarian, AuthRoles.Admin));
    options.AddPolicy(AuthPolicies.MobileOrRobotOrLibrarian, policy => policy
        .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, RobotHeaderAuthenticationHandler.SchemeName)
        .RequireRole(AuthRoles.Mobile, AuthRoles.Robot, AuthRoles.Librarian, AuthRoles.Admin));
});

builder.Services.AddControllers(options =>
{
    options.Filters.Add<ApiErrorResultFilter>();
    options.Filters.Add<ResourceIdentityFilter>();
})
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var message = string.Join(
                "; ",
                context.ModelState.Values
                    .SelectMany(entry => entry.Errors)
                    .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                        ? "Dữ liệu yêu cầu không hợp lệ."
                        : error.ErrorMessage));
            return new BadRequestObjectResult(BaseResponse<object>.Failure(
                ApiErrorFormatter.Localize(StatusCodes.Status400BadRequest, message)));
        };
    })
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter()));
builder.Services.AddSignalR().AddJsonProtocol(options =>
    options.PayloadSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter()));
builder.Services.AddOptions<VoiceToolsOptions>()
    .Bind(builder.Configuration.GetSection(VoiceToolsOptions.SectionName))
    .Validate(options => !string.IsNullOrWhiteSpace(options.ApiToken),
        "VoiceTools:ApiToken must be configured.")
    .ValidateOnStart();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<RobotWorkflowDispatcher>();
builder.Services.AddScoped<LiBotVoiceTools>();
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<LiBotVoiceTools>();
builder.Services.AddHttpClient("RobotCamera", client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    ConnectTimeout = TimeSpan.FromSeconds(5)
});
builder.Services.AddSingleton<IPatrolNotificationPublisher, PatrolNotificationHubPublisher>();
builder.Services.AddCors(options => options.AddPolicy("Frontend", policy =>
{
    var origins = builder.Configuration.GetSection("CorsAllowedOrigins").Get<string[]>()
        ?? ["http://localhost:5173"];
    policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
}));
builder.Services.AddSingleton<IRobotRuntimeEventPublisher, RobotRuntimeHubPublisher>();
builder.Services.AddScoped<IRobotMqttRpcDispatcher, RobotMqttRpcDispatcher>();
builder.Services.AddSingleton<IRobotTelemetryUpdatedHandler>(provider =>
    provider.GetRequiredService<LowBatteryChargingCoordinator>());
var robotRpcBaseUrl = builder.Configuration[$"{RobotMqttOptions.SectionName}:InternalApiBaseUrl"]
    ?? "http://127.0.0.1:5205";
builder.Services.AddHttpClient("RobotMqttRpc", client =>
{
    client.BaseAddress = new Uri(robotRpcBaseUrl, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(30);
});
var inventoryVisionBaseUrl = builder.Configuration["InventoryVision:BaseUrl"]
    ?? "http://127.0.0.1:8001";
builder.Services.AddHttpClient("InventoryVision", client =>
{
    client.BaseAddress = new Uri(inventoryVisionBaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "LiBot API",
        Version = "v1",
        Description = "API quản lý thư viện, workflow/job và điều khiển robot LiBot. Mỗi nhóm endpoint có mô tả chức năng; xem XML documentation tại các operation để biết mục đích và cách sử dụng."
    });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter JWT as: Bearer {token}"
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme
        {
            Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
        }] = Array.Empty<string>()
    });
    options.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, "LiBot.Api.xml"), includeControllerXmlComments: true);
});
builder.Services.AddLiBotApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSingleton<MapFileStorage>();
builder.Services.AddSingleton<MediaMtxTokenService>();
builder.Services.AddSingleton<IdleReturnCoordinator>();
builder.Services.AddSingleton<RobotSessionRegistry>();
builder.Services.AddSingleton<IRobotSessionRegistry>(provider => provider.GetRequiredService<RobotSessionRegistry>());
builder.Services.AddHostedService(provider => provider.GetRequiredService<RobotSessionRegistry>());
builder.Services.AddSingleton<LowBatteryChargingCoordinator>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<LowBatteryChargingCoordinator>());
builder.Services.AddSingleton<PendingJobDispatcher>();
builder.Services.AddSingleton<IPendingJobDispatcher>(provider => provider.GetRequiredService<PendingJobDispatcher>());
builder.Services.AddHostedService(provider => provider.GetRequiredService<PendingJobDispatcher>());

var app = builder.Build();

if (useLocalDevelopmentAuthentication)
    app.Logger.LogWarning("Local development authorization bypass is enabled for all requests reaching this API.");

if (builder.Configuration.GetValue("Database:ApplyMigrations", true))
    await app.Services.InitializeLiBotDatabaseAsync();

if (app.Environment.IsDevelopment() ||
    app.Configuration.GetValue("Swagger:Enabled", true))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else if (app.Configuration.GetValue<bool>("HttpsRedirection:Enabled"))
{
    app.UseHttpsRedirection();
}

app.UseMiddleware<ExceptionMiddleware>();
app.UseCors("Frontend");
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<RobotHub>("/robotHub");
app.MapMcp("/mcp/voice-tools")
    .AllowAnonymous()
    .AddEndpointFilter(async (context, next) =>
    {
        var configuredToken = context.HttpContext.RequestServices
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<VoiceToolsOptions>>()
            .Value.ApiToken;
        var authorization = context.HttpContext.Request.Headers.Authorization.ToString();
        const string bearerPrefix = "Bearer ";

        if (!authorization.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase) ||
            !TokensMatch(authorization[bearerPrefix.Length..], configuredToken))
            return Results.Unauthorized();

        return await next(context);
    });

app.Run();

static bool TokensMatch(string presentedToken, string configuredToken)
{
    var presented = Encoding.UTF8.GetBytes(presentedToken);
    var configured = Encoding.UTF8.GetBytes(configuredToken);
    return CryptographicOperations.FixedTimeEquals(presented, configured);
}
