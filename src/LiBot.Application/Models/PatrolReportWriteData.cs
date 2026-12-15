using LiBot.Domain.Enums;

namespace LiBot.Application.Models;

public sealed record PatrolReportWriteData(PatrolReportStatus Status, string Data, bool OnlyWhileProcessing = false);
