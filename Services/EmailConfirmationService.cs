using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Services;

public sealed class EmailConfirmationService(UserManager<ApplicationUser> users, SmtpEmailSender sender, IConfiguration configuration)
{
    public const string Provider = "WorkFlow.EmailConfirmation";
    public const string RequiredToken = "Required";

    public async Task<bool> RequiresConfirmation(ApplicationUser user) => !user.EmailConfirmed &&
        await users.GetAuthenticationTokenAsync(user, Provider, RequiredToken) == "true";

    public async Task Send(ApplicationUser user)
    {
        var origin = configuration["Email:PublicOrigin"];
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException("Email:PublicOrigin HTTPS uygulama adresi olmalıdır.");
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var encoded = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        var link = QueryHelpers.AddQueryString(new Uri(uri, "/Account/ConfirmEmail").AbsoluteUri,
            new Dictionary<string, string?> { ["userId"] = user.Id, ["token"] = encoded });
        await sender.Send(user.Email!, "WorkFlow e-posta doğrulama", $"E-posta adresinizi doğrulamak için bağlantıyı açın. Bağlantı 24 saat geçerlidir.\n\n{link}\n\nBu isteği siz yapmadıysanız bu e-postayı yok sayabilirsiniz.");
    }

    public async Task<bool> Confirm(string userId, string encoded)
    {
        if (userId.Length > 450 || encoded.Length > 4096) return false;
        var user = await users.FindByIdAsync(userId);
        if (user is null || user.EmailConfirmed) return false;
        string token;
        try { token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded)); }
        catch (FormatException) { return false; }
        return (await users.ConfirmEmailAsync(user, token)).Succeeded;
    }
}
