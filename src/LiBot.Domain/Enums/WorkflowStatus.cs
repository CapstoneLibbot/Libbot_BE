using System.Text.Json.Serialization;

namespace LiBot.Domain.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WorkflowStatus
{
    Draft = 1,
    Active = 2,
    Inactive = 3
}
