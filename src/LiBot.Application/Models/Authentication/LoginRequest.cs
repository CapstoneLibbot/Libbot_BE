namespace LiBot.Application.Models.Authentication;

public sealed record LoginRequest(string EmailOrUsername, string Password);
