using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using LiBot.Api.Authentication;
using LiBot.Application.Interfaces;
using LiBot.Application.Models.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace LiBot.Api.Services;

/// <summary>Allow-listed operation RPC facade that reuses the existing HTTP application pipeline.</summary>
public sealed class RobotMqttRpcDispatcher(
    IHttpClientFactory httpClientFactory,
    IOptions<JwtOptions> jwtOptions) : IRobotMqttRpcDispatcher
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<RobotMqttRpcResult> DispatchAsync(
        string runtimeId,
        string operation,
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        if (runtimeId is not ("real" or "sim"))
            return new RobotMqttRpcResult(403, null, "Unknown robot runtime.");
        var requestedRuntime = Value(payload, "runtimeId");
        if (requestedRuntime is not null
            && !string.Equals(requestedRuntime, runtimeId, StringComparison.OrdinalIgnoreCase))
            return new RobotMqttRpcResult(403, null, "RPC runtime does not match its MQTT topic.");

        if (operation == "media.upload-token")
        {
            var token = CreateInternalToken(runtimeId, AuthRoles.Robot, TimeSpan.FromMinutes(5));
            return new RobotMqttRpcResult(200, JsonSerializer.SerializeToElement(new
            {
                accessToken = token,
                expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5)
            }, JsonOptions));
        }

        if (!TryResolve(operation, runtimeId, payload, out var method, out var path, out var hasBody))
            return new RobotMqttRpcResult(400, null, $"Unsupported robot RPC operation '{operation}'.");

        using var request = new HttpRequestMessage(method, path);
        if (hasBody)
            request.Content = new StringContent(payload.GetRawText(), Encoding.UTF8, "application/json");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", CreateInternalToken(runtimeId, AuthRoles.Admin, TimeSpan.FromMinutes(1)));

        using var response = await httpClientFactory.CreateClient("RobotMqttRpc")
            .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        JsonElement? result = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                result = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                result = JsonSerializer.SerializeToElement(new { message = text }, JsonOptions);
            }
        }

        string? error = null;
        if (!response.IsSuccessStatusCode)
            error = TryReadMessage(result) ?? $"Backend returned HTTP {(int)response.StatusCode}.";
        return new RobotMqttRpcResult((int)response.StatusCode, result, error);
    }

    private string CreateInternalToken(string runtimeId, string role, TimeSpan lifetime)
    {
        var config = jwtOptions.Value;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config.Key));
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            issuer: config.Issuer,
            audience: config.Audience,
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, $"mqtt:{runtimeId}"),
                new Claim(ClaimTypes.NameIdentifier, $"mqtt:{runtimeId}"),
                new Claim(ClaimTypes.Name, $"mqtt:{runtimeId}"),
                new Claim(ClaimTypes.Role, role)
            ],
            notBefore: now,
            expires: now.Add(lifetime),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static bool TryResolve(
        string operation,
        string runtimeId,
        JsonElement payload,
        out HttpMethod method,
        out string path,
        out bool hasBody)
    {
        method = HttpMethod.Get;
        path = string.Empty;
        hasBody = false;
        var id = Value(payload, "id", "mapId", "bookId", "facilityId", "jobId");
        var query = Uri.EscapeDataString(Value(payload, "query") ?? string.Empty);
        var matchMode = Uri.EscapeDataString(Value(payload, "matchMode") ?? "FUZZY");

        switch (operation)
        {
            case "maps.latest": path = "/api/robot-runtimes/real/maps/latest"; return true;
            case "maps.get" when id is not null: path = $"/api/maps/{Segment(id)}"; return true;
            case "maps.zones" when id is not null: path = $"/api/maps/{Segment(id)}/zones"; return true;
            case "maps.endpoints" when id is not null: path = $"/api/maps/{Segment(id)}/endpoints"; return true;
            case "books.search": path = $"/api/book-guidance/search?query={query}&matchMode={matchMode}"; return runtimeId == "real";
            case "books.get" when id is not null: path = $"/api/book-guidance/books/{Segment(id)}"; return runtimeId == "real";
            case "books.feedback": method = HttpMethod.Post; path = "/api/book-guidance/feedback"; hasBody = true; return runtimeId == "real";
            case "facilities.search": path = $"/api/facility-guidance/search?query={query}&matchMode={matchMode}"; return runtimeId == "real";
            case "facilities.get" when id is not null: path = $"/api/facility-guidance/facilities/{Segment(id)}"; return runtimeId == "real";
            case "facilities.feedback": method = HttpMethod.Post; path = "/api/facility-guidance/feedback"; hasBody = true; return runtimeId == "real";
            case "simulation.books.search": path = $"/api/workflow-data/simulation/books/search?query={query}"; return runtimeId == "sim";
            case "simulation.books.get" when id is not null: path = $"/api/workflow-data/simulation/books/{Segment(id)}"; return runtimeId == "sim";
            case "simulation.facilities.search": path = $"/api/workflow-data/simulation/facilities/search?query={query}"; return runtimeId == "sim";
            case "simulation.facilities.get" when id is not null: path = $"/api/workflow-data/simulation/facilities/{Segment(id)}"; return runtimeId == "sim";
            case "inventory.scan": method = HttpMethod.Post; path = "/api/workflow-data/inventory/scan"; hasBody = true; return true;
            case "inventory.report": method = HttpMethod.Post; path = "/api/workflow-data/inventory/reports"; hasBody = true; return true;
            case "inventory.action": method = HttpMethod.Post; path = "/api/workflow-data/inventory/actions"; hasBody = true; return true;
            case "inventory.visual-check": method = HttpMethod.Post; path = "/api/workflow-data/inventory/visual-checks"; hasBody = true; return true;
            case "patrol.observation": method = HttpMethod.Post; path = "/api/workflow-data/patrol/observations"; hasBody = true; return true;
            case "patrol.report": method = HttpMethod.Post; path = "/api/workflow-data/patrol/reports"; hasBody = true; return true;
            case "patrol.action": method = HttpMethod.Post; path = "/api/workflow-data/patrol/actions"; hasBody = true; return true;
            case "patrol.capture-simulation": method = HttpMethod.Post; path = "/api/workflow-data/patrol/captures/simulation"; hasBody = true; return runtimeId == "sim";
            case "job.execution.state" when id is not null:
                method = HttpMethod.Post; path = $"/api/jobs/{Segment(id)}/execution/events/state"; hasBody = true; return true;
            case "job.execution.completed" when id is not null:
                method = HttpMethod.Post; path = $"/api/jobs/{Segment(id)}/execution/completed"; hasBody = true; return true;
            default: return false;
        }
    }

    private static string? Value(JsonElement payload, params string[] names)
    {
        if (payload.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            if (payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        return null;
    }

    private static string Segment(string value) => Uri.EscapeDataString(value);

    private static string? TryReadMessage(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } value) return null;
        foreach (var key in new[] { "message", "detail", "title" })
        {
            if (value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String)
                return item.GetString();
        }
        return null;
    }
}
