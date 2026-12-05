using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;
using UniDocs.Models;

namespace UniDocs.Services;

/// <summary>Ends a signed-in session when its account is locked, changes role or changes password.</summary>
public sealed class AccountSession(AppDbContext db) : CookieAuthenticationEvents
{
    private const string PasswordStampClaim = "unidocs:password";

    public static ClaimsPrincipal CreatePrincipal(User user) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
        new Claim(ClaimTypes.Name, user.FirstName + " " + user.LastName),
        new Claim(ClaimTypes.Email, user.Email),
        new Claim(ClaimTypes.Role, user.Role.ToString()),
        new Claim(PasswordStampClaim, PasswordStamp(user.PasswordHash))
    ], CookieAuthenticationDefaults.AuthenticationScheme));

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        if (int.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out int id))
        {
            var account = await db.Users.Where(u => u.Id == id)
                .Select(u => new { u.IsActive, u.Role, u.PasswordHash })
                .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
            if (account is { IsActive: true } && principal!.IsInRole(account.Role.ToString()) &&
                principal!.FindFirstValue(PasswordStampClaim) == PasswordStamp(account.PasswordHash))
                return;
        }
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
    {
        // A form address cannot be opened after signing in. Return to the page that held the form.
        var request = context.Request;
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        {
            var returnUrl = Uri.TryCreate(request.Headers.Referer, UriKind.Absolute, out var page) &&
                page.Authority == request.Host.Value ? page.PathAndQuery : "/";
            context.RedirectUri = request.PathBase + context.Options.LoginPath +
                QueryString.Create(context.Options.ReturnUrlParameter, returnUrl);
        }
        return base.RedirectToLogin(context);
    }

    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
    {
        // The visitor is already signed in, so another login form would not help.
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    // BCrypt salts every hash, so any password change produces a different stamp.
    private static string PasswordStamp(string passwordHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)), 0, 16);
}
