namespace LiBot.Application.Models.Authentication;

public static class AuthRoles
{
    public const string Admin = "Admin";
    public const string Librarian = "Librarian";
    public const string Reader = "Reader";
    public const string Robot = "Robot";

    public static readonly IReadOnlySet<string> Supported = new HashSet<string>(
        new[] { Admin, Librarian, Reader, Robot }, StringComparer.OrdinalIgnoreCase);
}
