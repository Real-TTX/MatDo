using MatDo.Data;

namespace MatDo.Services;

/// <summary>What the shell needs to know about the signed-in person, read once per request from the session (no query of its own): the account and its person.</summary>
public sealed record UserSnapshot(long Id, string Email, string DisplayName, UserRole Role, string Theme, string Scheme, string TimeZone, string Language);

/// <summary>
/// The signed-in account of a request of the standalone MatDo (its sign-in, settings and administration). MatDo's pages see the person as a
/// <see cref="Hosting.DoActor"/> (<see cref="Platform.StandaloneDoHost"/>), never this.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor accessor)
{
    public const string ItemKey = "MatDo.User";

    /// <summary>The device of the API for apps the request came with (set by its token, <see cref="Apps.AppTokenHandler"/>).</summary>
    public const string AppDeviceKey = "MatDo.AppDevice";

    /// <summary>The app of that device (<c>thixdo</c>, <c>matdo-ios</c>).</summary>
    public const string AppClientKey = "MatDo.AppClient";

    public UserSnapshot? Snapshot => accessor.HttpContext?.Items[ItemKey] as UserSnapshot;

    public bool IsAuthenticated => Snapshot is not null;

    public long? Id => Snapshot?.Id;

    /// <summary>The id of the signed-in person; throws when there is none (only call it behind the sign-in).</summary>
    public long RequiredId => Snapshot?.Id ?? throw new InvalidOperationException("No signed-in user.");

    public bool IsAdmin => Snapshot?.Role == UserRole.Admin;

    public string DisplayName => Snapshot?.DisplayName ?? string.Empty;

    public string TimeZone => Snapshot?.TimeZone ?? "Europe/Berlin";

    public DateOnly Today => Dates.Today(TimeZone);

    public string RoleName => Localization.Text.T(Snapshot?.Role == UserRole.Admin ? "Common.Role.Admin" : "Common.Role.User");
}
