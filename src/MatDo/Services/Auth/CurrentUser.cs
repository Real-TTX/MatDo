using MatDo.Data;

namespace MatDo.Services;

/// <summary>What the pages need to know about the signed-in person, read once per request from the session (no query of its own).</summary>
public sealed record UserSnapshot(long Id, string Email, string DisplayName, UserRole Role, string Theme, string Scheme, string TimeZone, string Language);

/// <summary>The signed-in user of the request. Background work and the webhook have none (<see cref="Id"/> is <c>null</c>).</summary>
public sealed class CurrentUser(IHttpContextAccessor accessor)
{
    public const string ItemKey = "MatDo.User";

    /// <summary>The device of the API for apps the request came with (set by its token, <see cref="Apps.AppTokenHandler"/>).</summary>
    public const string AppDeviceKey = "MatDo.AppDevice";

    /// <summary>Set by the webhook: the person the token belongs to (the audit columns name them).</summary>
    public long? ActingUserId { get; set; }

    public UserSnapshot? Snapshot => accessor.HttpContext?.Items[ItemKey] as UserSnapshot;

    public bool IsAuthenticated => Snapshot is not null;

    /// <summary>The device of the API for apps this request came from; null for a page, the webhook or background work.</summary>
    public long? AppDeviceId => accessor.HttpContext?.Items[AppDeviceKey] as long?;

    /// <summary>The live stream of that device (LiveService): it is not told about its own changes.</summary>
    public string? AppDeviceTab => AppDeviceId is { } id ? LiveService.AppTabPrefix + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    public long? Id => Snapshot?.Id ?? ActingUserId;

    /// <summary>The id of the signed-in person; throws when there is none (only call it behind the sign-in).</summary>
    public long RequiredId => Snapshot?.Id ?? throw new InvalidOperationException("No signed-in user.");

    public bool IsAdmin => Snapshot?.Role == UserRole.Admin;

    public string DisplayName => Snapshot?.DisplayName ?? string.Empty;

    public string TimeZone => Snapshot?.TimeZone ?? "Europe/Berlin";

    public DateOnly Today => Dates.Today(TimeZone);

    public string RoleName => Localization.Text.T(Snapshot?.Role == UserRole.Admin ? "Common.Role.Admin" : "Common.Role.User");
}
