using System.Text.Json.Serialization;

namespace LiBot.Domain.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PatrolReportStatus
{
    Process = 1,
    Complete = 2,
    Fail = 3,
    PartiallyCompleted = 4
}
