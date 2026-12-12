namespace MatDo.Hosting;

/// <summary>How a person reaches MatDo in a request: a page of a browser, or a device through the API for apps.</summary>
public enum DoChannel
{
    Browser = 0,
    Device = 1,
}

/// <summary>
/// Who acts: MatDo's own picture of the person of a request, made by the host at its edge (the standalone MatDo from its cookie or the token of a device, MatCloud's
/// adapter from MatCloud's actor). The business layer only ever sees this, never the host's user, actor or <c>HttpContext</c> (MatDesign docs/PRODUCT-MODULES.md section 1a).
/// </summary>
/// <param name="PersonId">The host's account id = the id of the <see cref="Data.Person"/>.</param>
/// <param name="DisplayName">The name of the person.</param>
/// <param name="IsAdmin">An administrator of the host (sees the numbers of the installation, never the tasks of others).</param>
/// <param name="Channel">A browser or a device.</param>
/// <param name="DeviceId">The host's id of the device (its live stream is not told about its own changes); null for a browser.</param>
/// <param name="DeviceClient">The app of the device (<c>thixdo</c>, <c>matdo-ios</c>): where a new task came from; null for a browser.</param>
/// <param name="Language">en or de; empty = the language of the request.</param>
/// <param name="TimeZone">The IANA zone "today" is computed in.</param>
public sealed record DoActor(
    long PersonId,
    string DisplayName,
    bool IsAdmin,
    DoChannel Channel,
    long? DeviceId,
    string? DeviceClient,
    string Language,
    string TimeZone);

/// <summary>A person as the host knows it: for the names of ids, whether an account still signs in, and the one person a team adds.</summary>
/// <param name="Id">The host's account id.</param>
/// <param name="DisplayName">The name.</param>
/// <param name="Email">The address of the account, lower case (empty when the host keeps none).</param>
/// <param name="IsActive">Whether the account signs in (and so gets notifications and webhook tasks).</param>
public sealed record DoPerson(long Id, string DisplayName, string Email, bool IsActive);

/// <summary>What the host found for the text a team adds: the person, or nothing, or why the text cannot name anybody.</summary>
public sealed record DoLookup(DoPerson? Person, string? Problem = null);

/// <summary>
/// The seam between MatDo and the one who hosts it: the standalone MatDo (<c>src/MatDo</c>) and MatCloud (through <c>MatDo.CloudModule</c>) implement it once,
/// as a scoped service. MatDo.Web knows nothing of its host beyond these answers (MatDesign docs/PRODUCT-MODULES.md sections 1 and 1a).
/// </summary>
public interface IDoHost
{
    /// <summary>Who acts in this request; null outside a request (background work) and for a request without a signed-in person (the webhook names its owner itself).</summary>
    DoActor? Actor { get; }

    /// <summary>The address MatDo's pages live under: <c>/</c> in the standalone MatDo, <c>/Do</c> in MatCloud (the scripts read it from the shell's <c>data-matdo-base</c>).</summary>
    string BasePath { get; }

    /// <summary>The address of the person's settings in the host (MatDo's settings pages lead back there): <c>/Account</c> in the standalone MatDo.</summary>
    string SettingsUrl { get; }

    /// <summary>The layout of the host that MatDo's pages are drawn in (its menu, its bar, its brand).</summary>
    string Layout { get; }

    /// <summary>The connection to the host's PostgreSQL: MatDo's tables are there in the schema <c>matdo</c>.</summary>
    string ConnectionString { get; }

    /// <summary>The host's clock.</summary>
    TimeProvider Clock { get; }

    /// <summary>The address the host is reached at from outside (webhook addresses, device sign-ins, the subject of the push); null = the address of the request.</summary>
    Task<string?> PublicUrlAsync(CancellationToken ct = default);

    /// <summary>The address the push services may write to about this installation (an administrator's), for the subject of the push when there is no https address.</summary>
    Task<string?> ContactAsync(CancellationToken ct = default);

    /// <summary>The people of these ids that the host still knows (a gone account is missing).</summary>
    Task<IReadOnlyList<DoPerson>> PeopleAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default);

    /// <summary>
    /// The one person a team adds, by exactly what was typed (never a list of all accounts): the standalone MatDo by the exact address, MatCloud by its exact
    /// sign-in name (or by an address, once MatCloud keeps one). <see cref="DoLookup.Person"/> is null when there is no such account; <see cref="DoLookup.Problem"/>
    /// is the host's message (in the language of the request) when the text cannot be a name at all (not an address, in the standalone MatDo).
    /// </summary>
    Task<DoLookup> FindPersonAsync(string text, CancellationToken ct = default);
}
