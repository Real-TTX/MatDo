using MatDo.Hosting;

namespace MatDo.Services;

/// <summary>
/// The person of the request as MatDo's pages and endpoints use it: the <see cref="DoActor"/> the host made at its edge (<see cref="IDoHost.Actor"/>). Background work
/// and the webhook have none (<see cref="Id"/> is <c>null</c>); the webhook names the owner of its token (<see cref="ActingUserId"/>, for the audit columns).
/// </summary>
public sealed class CurrentPerson(IDoHost host)
{
    private DoActor? _actor;
    private bool _read;

    /// <summary>Set by the webhook: the person the token belongs to (the audit columns name them).</summary>
    public long? ActingUserId { get; set; }

    public DoActor? Actor
    {
        get
        {
            if (!_read)
            {
                _actor = host.Actor;
                _read = true;
            }

            return _actor;
        }
    }

    public bool IsAuthenticated => Actor is not null;

    /// <summary>The device of the API for apps this request came from; null for a page, the webhook or background work.</summary>
    public long? AppDeviceId => Actor is { Channel: DoChannel.Device } a ? a.DeviceId : null;

    /// <summary>The app of that device (<c>thixdo</c>, <c>matdo-ios</c>).</summary>
    public string? AppDeviceClient => Actor is { Channel: DoChannel.Device } a ? a.DeviceClient : null;

    /// <summary>The live stream of that device (LiveService): it is not told about its own changes.</summary>
    public string? AppDeviceTab => AppDeviceId is { } id ? LiveService.AppTabPrefix + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    public long? Id => Actor?.PersonId ?? ActingUserId;

    /// <summary>The id of the signed-in person; throws when there is none (only call it behind the sign-in).</summary>
    public long RequiredId => Actor?.PersonId ?? throw new InvalidOperationException("No signed-in person.");

    public bool IsAdmin => Actor?.IsAdmin == true;

    public string DisplayName => Actor?.DisplayName ?? string.Empty;

    public string Language => Actor?.Language ?? string.Empty;

    public string TimeZone => Actor?.TimeZone ?? "Europe/Berlin";

    public DateOnly Today => Dates.Today(TimeZone);

    /// <summary>The time it is in the zone of the person.</summary>
    public TimeOnly Now => Dates.Now(TimeZone);
}
