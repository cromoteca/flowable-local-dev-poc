using System.Security.Claims;

namespace FruitApi.Extensions;

public static class ClaimsPrincipalExtensions
{
    public static string CustomerEmail(this ClaimsPrincipal user) =>
        user.FindFirst("email")?.Value ?? user.FindFirst(ClaimTypes.Email)?.Value ?? "";
}
