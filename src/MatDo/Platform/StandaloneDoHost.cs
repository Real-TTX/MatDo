using MatDo.Data;
using MatDo.Hosting;
using MatDo.Localization;
using MatDo.Services;
using MatPlatform;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Platform;

/// <summary>
/// The standalone MatDo as MatDo's host (<see cref="IDoHost"/>, MatDesign docs/PRODUCT-MODULES.md section 1): the person of a request comes from the cookie's
/// session or the token of a device (both put a <see cref="UserSnapshot"/> into the request), a team adds a person by the exact address of an account, the
/// public address is <c>MAT_PUBLIC_URL</c> or the stored one, the pages are drawn in the shell's <c>_Layout</c> at <c>/</c>.
/// </summary>
public sealed class StandaloneDoHost(IHttpContextAccessor accessor, IConfiguration configuration, MatPlatformSettings platform, AppDbContext accounts, IServiceProvider services) : IDoHost
{
    public DoActor? Actor
    {
        get
        {
            var http = accessor.HttpContext;
            if (http?.Items[CurrentUser.ItemKey] is not UserSnapshot user)
            {
                return null;
            }

            var device = http.Items[CurrentUser.AppDeviceKey] as long?;
            return new DoActor(
                user.Id,
                user.DisplayName,
                user.Role == UserRole.Admin,
                device is null ? DoChannel.Browser : DoChannel.Device,
                device,
                http.Items[CurrentUser.AppClientKey] as string,
                user.Language,
                user.TimeZone);
        }
    }

    public string BasePath => "/";

    public string Layout => "_Layout";

    public string SettingsUrl => "/Account";

    public string ConnectionString => ShellDatabase.Connection(configuration);

    public TimeProvider Clock => TimeProvider.System;

    public async Task<string?> PublicUrlAsync(CancellationToken ct = default)
    {
        var settings = await accounts.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);
        return platform.AppPublicUrl ?? InstanceService.NormalizePublicUrl(settings?.PublicUrl);
    }

    public async Task<string?> ContactAsync(CancellationToken ct = default)
        => await accounts.Users.Where(u => u.Role == UserRole.Admin).OrderBy(u => u.Id).Select(u => u.Email).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<DoPerson>> PeopleAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var users = await accounts.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.Email, u.IsActive }).ToListAsync(ct);
        var names = await NamesAsync([.. users.Select(u => u.Id)], ct);
        return [.. users.Select(u => new DoPerson(u.Id, names.GetValueOrDefault(u.Id, u.Email), u.Email, u.IsActive))];
    }

    public async Task<DoLookup> FindPersonAsync(string text, CancellationToken ct = default)
    {
        var email = AccountService.Normalize(text);
        if (!AccountService.IsEmail(email))
        {
            return new DoLookup(null, Text.T("Account.Email.Invalid"));
        }

        var user = await accounts.Users.AsNoTracking().Where(u => u.Email == email && u.IsActive).Select(u => new { u.Id, u.Email }).FirstOrDefaultAsync(ct);
        if (user is null)
        {
            return new DoLookup(null);
        }

        var names = await NamesAsync([user.Id], ct);
        return new DoLookup(new DoPerson(user.Id, names.GetValueOrDefault(user.Id, user.Email), user.Email, true));
    }

    /// <summary>The names are MatDo's (the person keeps the name the account was given).</summary>
    private Task<Dictionary<long, string>> NamesAsync(List<long> ids, CancellationToken ct)
        => services.GetRequiredService<MatDoDb>().People.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
}

/// <summary>The connection to the standalone MatDo's PostgreSQL: the accounts (schema public) and MatDo's data (schema matdo) are in the same database.</summary>
public static class ShellDatabase
{
    /// <summary>The connection string of appsettings.json fits the compose files, no variable is needed.</summary>
    public static string Connection(IConfiguration configuration)
        => configuration.GetConnectionString("Default") ?? "Host=db;Port=5432;Database=matdo;Username=matdo;Password=matdo";
}
