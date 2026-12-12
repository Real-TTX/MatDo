using System.Globalization;
using MatDo.Services;
using Microsoft.AspNetCore.Localization;

namespace MatDo.Localization;

/// <summary>The language of a request in the standalone MatDo: the account, else the choice on the sign-in page (a cookie), else the browser (Accept-Language), else English.</summary>
public static class AccountLanguage
{
    public const string CookieName = ".MatDo.Language";

    /// <summary>The choice of somebody who is not signed in (the sign-in page), kept for a year.</summary>
    public static void SetCookie(HttpResponse response, string code, bool secure)
        => response.Cookies.Append(CookieName, Languages.Normalize(code), new CookieOptions
        {
            Expires = DateTimeOffset.UtcNow.AddYears(1),
            IsEssential = true,
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Path = "/",
        });
}

/// <summary>Account first (the session put the person into the request), then the cookie of the sign-in page; Accept-Language and the default follow in the pipeline.</summary>
public sealed class AccountLanguageProvider : RequestCultureProvider
{
    public override Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
    {
        var code = (httpContext.Items[CurrentUser.ItemKey] as UserSnapshot)?.Language;
        if (!Languages.IsSupported(code))
        {
            code = httpContext.Request.Cookies[AccountLanguage.CookieName];
        }

        return Task.FromResult(Languages.IsSupported(code)
            ? new ProviderCultureResult(CultureInfo.InvariantCulture.Name, Languages.Normalize(code))
            : null);
    }
}
