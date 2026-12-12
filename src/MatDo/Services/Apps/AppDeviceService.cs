using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MatDo.Data;
using MatDo.Localization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace MatDo.Services.Apps;

/// <summary>What a device gets when it starts its sign-in (RFC 8628 in short; MatKit's <c>DeviceStart</c>).</summary>
public sealed record DeviceStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

/// <summary>A sign-in of a device as the page <c>/Account/Apps/Link</c> shows it.</summary>
public sealed record DeviceRequest(long Id, string UserCode, string Client, string DeviceName, DateTime ExpiresDate);

/// <summary>A device a person connected (the page "Verbundene Apps").</summary>
public sealed record ConnectedApp(long Id, string Client, string DeviceName, DateTime CreateDate, DateTime? LastUsedDate);

/// <summary>What polling a device code gives.</summary>
public enum DevicePollState
{
    /// <summary>The person has not decided yet (428 <c>authorization_pending</c>).</summary>
    Pending,

    /// <summary>Allowed: <see cref="DevicePoll.Token"/> is handed out this once.</summary>
    Token,

    /// <summary>The person denied it (400 <c>access_denied</c>).</summary>
    Denied,

    /// <summary>Unknown, expired, fetched already, or the person was switched off (400 <c>expired_token</c>).</summary>
    Expired,
}

public sealed record DevicePoll(DevicePollState State, string? Token = null, string? AccountName = null);

/// <summary>
/// The sign-in of apps (ThixDo on a computer or a phone) without a password in the app: the device asks for a code (<see cref="StartAsync"/>), the person opens MatDo in
/// the browser (signed in as always, also through MatIdentity), compares the code and allows the device for their own account (<see cref="DecideAsync"/>); the device,
/// polling with its secret device code (<see cref="PollAsync"/>), then gets its token once. Only the SHA-256 of the device code and of the token are kept. A token works
/// only for the API for apps (<c>/api/apps/v1</c>), with the rights of its person; a new sign-in of the same client and device name replaces the old device, and
/// "Trennen" (<see cref="RevokeAsync"/>) ends it at once.
/// </summary>
public sealed class AppDeviceService(AppDbContext db)
{
    public const int Interval = 3;
    public const int ExpiresInSeconds = 600;
    public const string TokenPrefix = "mdo_";

    /// <summary>The clients of the family; another name is kept as it came (cut to 40 letters).</summary>
    public const string DesktopClient = "thixdo";
    public const string IosClient = "matdo-ios";

    /// <summary>The name the iPhone app had while it was called ThixDo (before 10.12.2026): still an iPhone.</summary>
    public const string OldIosClient = "thixdo-ios";

    /// <summary>Whether a client is the iPhone app of MatDo.</summary>
    public static bool IsIos(string? client) => client is IosClient or OldIosClient;

    // no 0/O, 1/I/L: what a person reads off a screen and types
    private const string Letters = "ABCDEFGHJKMNPQRSTUVWXYZ";

    private static int _generation;

    /// <summary>Forget what was cached about tokens (after a device was disconnected or replaced).</summary>
    public static void Invalidate() => Interlocked.Increment(ref _generation);

    internal static int Generation => Volatile.Read(ref _generation);

    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>A code like <c>WXYZ-1234</c> (the case and the dash do not matter when it is typed).</summary>
    public static string NormalizeUserCode(string? code)
    {
        var clean = new string((code ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return clean.Length == 8 ? $"{clean[..4]}-{clean[4..]}" : clean;
    }

    /// <summary>Starts the sign-in of a device; <paramref name="baseUrl"/> is the address of MatDo the person opens.</summary>
    public async Task<DeviceStart> StartAsync(string? client, string? deviceName, string baseUrl, CancellationToken ct = default)
    {
        var deviceCode = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = DateTime.UtcNow;
        string userCode;
        do
        {
            var letters = new string(Enumerable.Range(0, 4).Select(_ => Letters[RandomNumberGenerator.GetInt32(Letters.Length)]).ToArray());
            userCode = $"{letters}-{RandomNumberGenerator.GetInt32(10000):D4}";
        }
        while (await db.AppDeviceCodes.AnyAsync(d => d.UserCode == userCode && d.ExpiresDate > now, ct));

        db.AppDeviceCodes.Add(new AppDeviceCode
        {
            DeviceCodeHash = Hash(deviceCode),
            UserCode = userCode,
            Client = Cut(client, 40) is { Length: > 0 } c ? c : "app",
            DeviceName = Cut(deviceName, 120) is { Length: > 0 } d ? d : Text.T("Apps.UnknownDevice"),
            ExpiresDate = now.AddSeconds(ExpiresInSeconds),
        });
        await db.SaveChangesAsync(ct);
        var url = $"{baseUrl.TrimEnd('/')}/Account/Apps/Link?code={Uri.EscapeDataString(userCode)}";
        return new DeviceStart(deviceCode, userCode, url, Interval, ExpiresInSeconds);
    }

    /// <summary>
    /// The device asks whether the person allowed it. Allowed: the token is made and handed out this once (a device of the same person, client and name is replaced).
    /// </summary>
    public async Task<DevicePoll> PollAsync(string? deviceCode, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(deviceCode) || deviceCode.Length > 200)
        {
            return new DevicePoll(DevicePollState.Expired);
        }

        var hash = Hash(deviceCode);
        var code = await db.AppDeviceCodes.FirstOrDefaultAsync(d => d.DeviceCodeHash == hash, ct);
        if (code is null || code.FetchedDate is not null || code.ExpiresDate < DateTime.UtcNow)
        {
            return new DevicePoll(DevicePollState.Expired);
        }

        switch (code.State)
        {
            case AppDeviceCodeState.Pending:
                return new DevicePoll(DevicePollState.Pending);
            case AppDeviceCodeState.Denied:
                return new DevicePoll(DevicePollState.Denied);
        }

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == code.UserId && u.IsActive, ct);
        if (user is null)
        {
            return new DevicePoll(DevicePollState.Expired);
        }

        // claimed once: a second poll that ran at the same time finds it fetched
        var now = DateTime.UtcNow;
        var claimed = await db.AppDeviceCodes.Where(d => d.Id == code.Id && d.FetchedDate == null).ExecuteUpdateAsync(s => s.SetProperty(d => d.FetchedDate, now), ct);
        if (claimed == 0)
        {
            return new DevicePoll(DevicePollState.Expired);
        }

        var token = TokenPrefix + Base64Url(RandomNumberGenerator.GetBytes(32));
        await db.AppDevices.Where(d => d.UserId == user.Id && d.Client == code.Client && d.DeviceName == code.DeviceName).ExecuteDeleteAsync(ct);
        db.AppDevices.Add(new AppDevice { UserId = user.Id, Client = code.Client, DeviceName = code.DeviceName, TokenHash = Hash(token), CreateUserId = user.Id });
        await db.SaveChangesAsync(ct);
        Invalidate();
        var name = await db.People.Where(p => p.Id == user.Id).Select(p => p.DisplayName).FirstOrDefaultAsync(ct);
        return new DevicePoll(DevicePollState.Token, token, string.IsNullOrEmpty(name) ? user.Email : name);
    }

    /// <summary>A sign-in that waits for the person (by the code they see); null when there is none or it expired.</summary>
    public async Task<DeviceRequest?> FindAsync(string? userCode, CancellationToken ct = default)
    {
        var code = NormalizeUserCode(userCode);
        if (code.Length != 9)
        {
            return null;
        }

        var now = DateTime.UtcNow;
        return await db.AppDeviceCodes.AsNoTracking().Where(d => d.UserCode == code && d.State == AppDeviceCodeState.Pending && d.ExpiresDate > now)
            .OrderByDescending(d => d.Id)
            .Select(d => new DeviceRequest(d.Id, d.UserCode, d.Client, d.DeviceName, d.ExpiresDate)).FirstOrDefaultAsync(ct);
    }

    /// <summary>The person allows (or denies) a device for their own account. Null when the code waits for nobody any more, else the request.</summary>
    public async Task<DeviceRequest?> DecideAsync(long userId, string? userCode, bool allow, CancellationToken ct = default)
    {
        var request = await FindAsync(userCode, ct);
        if (request is null)
        {
            return null;
        }

        var changed = await db.AppDeviceCodes.Where(d => d.Id == request.Id && d.State == AppDeviceCodeState.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.State, allow ? AppDeviceCodeState.Allowed : AppDeviceCodeState.Denied)
                .SetProperty(d => d.UserId, userId)
                .SetProperty(d => d.UpdateUserId, userId)
                .SetProperty(d => d.UpdateDate, DateTime.UtcNow), ct);
        return changed == 0 ? null : request;
    }

    /// <summary>The apps a person connected (newest first).</summary>
    public async Task<List<ConnectedApp>> ListAsync(long userId, CancellationToken ct = default)
        => await db.AppDevices.AsNoTracking().Where(d => d.UserId == userId).OrderByDescending(d => d.CreateDate)
            .Select(d => new ConnectedApp(d.Id, d.Client, d.DeviceName, d.CreateDate, d.LastUsedDate)).ToListAsync(ct);

    /// <summary>The client of a device (<c>thixdo</c>, <c>matdo-ios</c>); null when it is gone.</summary>
    public Task<string?> ClientAsync(long deviceId, CancellationToken ct = default)
        => db.AppDevices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => d.Client).FirstOrDefaultAsync(ct);

    /// <summary>Disconnects an app of the person: its token stops working at once. Answers its name, null when it is not theirs.</summary>
    public async Task<string?> RevokeAsync(long userId, long id, CancellationToken ct = default)
    {
        var device = await db.AppDevices.FirstOrDefaultAsync(d => d.Id == id && d.UserId == userId, ct);
        if (device is null)
        {
            return null;
        }

        db.AppDevices.Remove(device);
        await db.SaveChangesAsync(ct);
        Invalidate();
        return device.DeviceName;
    }

    /// <summary>What the housekeeping removes: sign-ins that expired more than a day ago.</summary>
    public static Task<int> CleanUpAsync(AppDbContext db, DateTime now, CancellationToken ct)
        => db.AppDeviceCodes.Where(d => d.ExpiresDate < now.AddDays(-1)).ExecuteDeleteAsync(ct);

    /// <summary>The name of a client for people: "ThixDo", "MatDo für iPhone", or the client as it came.</summary>
    public static string ClientName(string client) => client switch
    {
        DesktopClient => Text.T("Apps.Client.Desktop"),
        IosClient or OldIosClient => Text.T("Apps.Client.Ios"),
        _ => client,
    };

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Cut(string? text, int max)
    {
        var value = new string((text ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return value.Length > max ? value[..max] : value;
    }
}

/// <summary>
/// The authentication of the API for apps: <c>Authorization: Bearer mdo_…</c>. The token is looked up by its hash (cached for a few seconds; a disconnect and every
/// change of a person forget the cache), the person must be active and not deleted. It sets the person of the request like a session of the browser does, so the
/// services see the same person, and the device (<see cref="CurrentUser.AppDeviceId"/>). A missing, unknown or disconnected token answers 401 with JSON, never the sign-in page.
/// </summary>
public sealed class AppTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AppDbContext db, IMemoryCache cache)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "MatDoApp";

    private static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(5);

    private sealed record Cached(long DeviceId, UserSnapshot User, DateTime? LastUsed, string Client);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = header["Bearer ".Length..].Trim();
        if (!token.StartsWith(AppDeviceService.TokenPrefix, StringComparison.Ordinal) || token.Length > 200)
        {
            return AuthenticateResult.Fail("Not a token of MatDo.");
        }

        var hash = AppDeviceService.Hash(token);
        var key = $"apptoken:{AppDeviceService.Generation}:{SessionService.Generation}:{hash}";
        if (!cache.TryGetValue(key, out Cached? found))
        {
            // the filter of the users hides a deleted person; a switched-off one is no one either
            var row = await db.AppDevices.AsNoTracking().Where(d => d.TokenHash == hash)
                .Select(d => new { d.Id, d.LastUsedDate, d.Client, d.User, Person = db.People.FirstOrDefault(p => p.Id == d.UserId) }).FirstOrDefaultAsync(Context.RequestAborted);
            found = row?.User is { IsActive: true } user ? new Cached(row.Id, SessionService.Snapshot(user, row.Person), row.LastUsedDate, row.Client) : null;
            cache.Set(key, found, TimeSpan.FromSeconds(20));
        }

        if (found is null)
        {
            return AuthenticateResult.Fail("The token is not valid (any more).");
        }

        var now = DateTime.UtcNow;
        if (found.LastUsed is null || now - found.LastUsed > TouchEvery)
        {
            var ip = Context.Connection.RemoteIpAddress?.ToString();
            await db.AppDevices.Where(d => d.Id == found.DeviceId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastUsedDate, now).SetProperty(d => d.LastIpAddress, ip), Context.RequestAborted);
            cache.Set(key, found with { LastUsed = now }, TimeSpan.FromSeconds(20));
        }

        Context.Items[CurrentUser.ItemKey] = found.User;
        Context.Items[CurrentUser.AppDeviceKey] = found.DeviceId;
        Context.Items[CurrentUser.AppClientKey] = found.Client;
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, found.User.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, found.User.Email),
            new(ClaimTypes.Role, found.User.Role.ToString()),
            new("app", found.DeviceId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        await WriteAsync("unauthorized", Text.T("Api.Apps.SignIn"));
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        await WriteAsync("forbidden", Text.T("Api.Apps.Forbidden"));
    }

    private Task WriteAsync(string error, string message)
    {
        Response.ContentType = "application/json; charset=utf-8";
        return Response.WriteAsync(JsonSerializer.Serialize(new { error, message }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
