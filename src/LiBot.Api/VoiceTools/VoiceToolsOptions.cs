namespace LiBot.Api.VoiceTools;

public sealed class VoiceToolsOptions
{
    public const string SectionName = "VoiceTools";

    /// <summary>Service-to-service bearer token used by the Voice Agent MCP client.</summary>
    public string ApiToken { get; init; } = string.Empty;

    /// <summary>Optional fallback robot ID if a voice session does not supply robotId.</summary>
    public string? GuidanceRobotId { get; init; }
}
