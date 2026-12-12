using MatCloud.Modules;
using MatDo.Hosting;
using Microsoft.AspNetCore.Http;

namespace MatDo.CloudModule;

/// <summary>
/// MatCloud as MatDo's host (<see cref="IDoHost"/>): the translation at the edge (MatDesign docs/PRODUCT-MODULES.md section 1a). MatCloud's <see cref="Actor"/>
/// becomes MatDo's <see cref="DoActor"/> (the account id is the person id), its accounts answer the people, its sharing lookup finds the one person a team adds,
/// its layout draws the pages under <c>/Do</c>, its database carries the schema <c>matdo</c>.
/// </summary>
public sealed class CloudDoHost(ICloudAccounts accounts, IModuleShell shell, IModuleDatabase database, IHttpContextAccessor http) : IDoHost
{
    private bool _read;
    private DoActor? _actor;

    public DoActor? Actor
    {
        get
        {
            if (!_read)
            {
                _actor = Translate(accounts.Current, shell);
                _read = true;
            }

            return _actor;
        }
    }

    public string BasePath => DoModule.HomePath;

    public string Layout => shell.Layout;

    /// <summary>MatCloud's page of the account (Konto); checked when MatCloud takes the module (step 4).</summary>
    public string SettingsUrl => "/Account";

    public string ConnectionString => database.ConnectionString;

    public TimeProvider Clock => TimeProvider.System;

    public Task<string?> PublicUrlAsync(CancellationToken ct = default) => shell.PublicUrlAsync(http.HttpContext, ct);

    public Task<string?> ContactAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);

    public async Task<IReadOnlyList<DoPerson>> PeopleAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => [.. (await accounts.FindManyAsync(ids, ct)).Values.Select(Person)];

    public async Task<DoLookup> FindPersonAsync(string text, CancellationToken ct = default)
        => new(await accounts.FindToShareWithAsync(text ?? string.Empty, ct) is { } account ? Person(account) : null);

    /// <summary>MatCloud's actor as MatDo's: the browser of an account, or a device of the app <c>do</c> (its name is the client MatDo shows).</summary>
    public static DoActor? Translate(Actor? actor, IModuleShell shell)
        => actor is null
            ? null
            : new DoActor(
                actor.UserId,
                string.Empty,
                actor.IsAdmin,
                actor.DeviceId is null ? DoChannel.Browser : DoChannel.Device,
                actor.DeviceId,
                actor.DeviceName,
                shell.Language,
                shell.TimeZone.Id);

    /// <summary>An account as a person of MatDo (the sign-in name is the address MatDo keeps: mostly the e-mail, LOGIN.md).</summary>
    public static DoPerson Person(CloudAccount account) => new(account.Id, account.DisplayName, account.SignInName, account.IsActive);
}
