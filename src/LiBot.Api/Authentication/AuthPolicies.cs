namespace LiBot.Api.Authentication;

public static class AuthPolicies
{
    public const string AdminOnly = "AdminOnly";
    public const string LibraryRead = "LibraryRead";
    public const string LibraryManagement = "LibraryManagement";
    public const string Robot = "Robot";
    public const string Mobile = "Mobile";
    public const string RobotOrLibrarian = "RobotOrLibrarian";
    public const string MobileOrRobotOrLibrarian = "MobileOrRobotOrLibrarian";
}
