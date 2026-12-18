
using System.Text.Json.Serialization;

namespace LiBot.Application.Models;

public sealed record NavigationGoalResponse(string CommandId, string Status);
