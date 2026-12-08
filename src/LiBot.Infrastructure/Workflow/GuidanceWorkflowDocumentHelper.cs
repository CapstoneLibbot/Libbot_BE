using System.Text.Json;
using System.Text.Json.Nodes;
using LiBot.Application.Models;

namespace LiBot.Infrastructure.Workflow;

/// <summary>
/// Resolves navigation coordinates and notification placeholders in a job-scoped copy
/// of the workflow loaded from the database, preserving any custom steps configured by admins.
/// </summary>
internal static class GuidanceWorkflowDocumentHelper
{
    public static RobotWorkflowDocument PrepareDocument(
        RobotWorkflowDocument sourceDocument,
        double x,
        double y,
        double theta,
        IReadOnlyDictionary<string, string> placeholders)
    {
        var updatedTasks = new List<RobotWorkflowTaskDocument>(sourceDocument.Tasks.Count);

        foreach (var task in sourceDocument.Tasks.OrderBy(item => item.Sequence))
        {
            var updatedSteps = new List<RobotWorkflowStepDocument>(task.Steps.Count);
            foreach (var step in task.Steps.OrderBy(item => item.Sequence))
            {
                var updatedConfig = ResolveStepConfiguration(step.Type, step.Configuration, x, y, theta, placeholders);
                updatedSteps.Add(step with { Configuration = updatedConfig });
            }

            updatedTasks.Add(task with { Steps = updatedSteps });
        }

        return sourceDocument with { Tasks = updatedTasks };
    }

    private static JsonElement ResolveStepConfiguration(
        string stepType,
        JsonElement configuration,
        double x,
        double y,
        double theta,
        IReadOnlyDictionary<string, string> placeholders)
    {
        var root = JsonNode.Parse(configuration.GetRawText()) as JsonObject;
        if (root is null) return configuration;

        var container = root["params"] as JsonObject ?? root;
        var normalizedType = stepType.Trim().ToUpperInvariant();

        if (normalizedType == "MOVE")
        {
            var targetNode = container["target"];
            var isPlaceholder = targetNode is null
                || (targetNode is JsonValue value
                    && value.TryGetValue<string>(out var targetText)
                    && (string.IsNullOrWhiteSpace(targetText) || targetText.Contains("${", StringComparison.Ordinal)));

            if (isPlaceholder)
            {
                container["target"] = new JsonObject
                {
                    ["x"] = x,
                    ["y"] = y,
                    ["theta"] = theta
                };
            }
        }
        else if (normalizedType == "NOTIFY")
        {
            ResolveTextField(container, "content", placeholders);
            ResolveTextField(container, "message", placeholders);
        }

        return JsonSerializer.SerializeToElement(root);
    }

    private static void ResolveTextField(
        JsonObject container,
        string fieldName,
        IReadOnlyDictionary<string, string> placeholders)
    {
        if (container[fieldName] is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrEmpty(text))
            return;

        var resolved = text;
        foreach (var (key, replacement) in placeholders)
        {
            resolved = resolved.Replace($"${{{key}}}", replacement, StringComparison.OrdinalIgnoreCase);
        }

        container[fieldName] = resolved;
    }
}
