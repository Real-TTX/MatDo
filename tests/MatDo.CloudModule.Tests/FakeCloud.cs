using System.Collections.Concurrent;
using MatCloud.Modules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace MatDo.CloudModule.Tests;

/// <summary>MatCloud's host services as the contract describes them, in memory: the accounts, the app switch, the shell, the database, the general sync.</summary>
public sealed class FakeCloud : ICloudAccounts, ICloudAppSwitch, IModuleShell, IModuleDatabase, IGeneralSync, IDeviceRoutes
{
    public FakeCloud(string connectionString) => ConnectionString = connectionString;

    public Actor? Current { get; set; }

    public Dictionary<long, CloudAccount> Accounts { get; } = [];

    public bool Enabled { get; set; } = true;

    /// <summary>The items of the general sync: (account, app, collection, key) → entry.</summary>
    public ConcurrentDictionary<(long User, string App, string Collection, string Key), SyncEntry> Items { get; } = new();

    public int Changes { get; private set; }

    public List<(long User, string App)> Deleted { get; } = [];

    public string ConnectionString { get; }

    public string Layout => "_Layout";

    public string Language => "de";

    public TimeZoneInfo TimeZone => TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public Task<string?> PublicUrlAsync(HttpContext? http, CancellationToken ct = default) => Task.FromResult<string?>("https://cloud.example.com");

    public Task<CloudAccount?> FindAsync(long id, CancellationToken ct = default) => Task.FromResult(Accounts.GetValueOrDefault(id));

    public Task<IReadOnlyDictionary<long, CloudAccount>> FindManyAsync(IEnumerable<long> ids, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<long, CloudAccount>>(ids.Where(Accounts.ContainsKey).Distinct().ToDictionary(id => id, id => Accounts[id]));

    public Task<CloudAccount?> FindBySignInNameAsync(string signInName, CancellationToken ct = default)
        => Task.FromResult(Accounts.Values.FirstOrDefault(a => string.Equals(a.SignInName, signInName, StringComparison.OrdinalIgnoreCase)));

    public Task<CloudAccount?> FindToShareWithAsync(string typed, CancellationToken ct = default)
        => Task.FromResult(Accounts.Values.FirstOrDefault(a => a.IsActive && string.Equals(a.SignInName, typed.Trim(), StringComparison.OrdinalIgnoreCase)));

    public Task<bool> IsEnabledAsync(string appId, CancellationToken ct = default) => Task.FromResult(Enabled);

    public string SwitchedOffText(string appId) => "Die App ist ausgeschaltet.";

    public Task<IReadOnlyList<SyncEntry>> ItemsAsync(Actor actor, string appId, string collection, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<SyncEntry>>([.. Items.Where(i => i.Key.User == actor.UserId && i.Key.App == appId && i.Key.Collection == collection && !i.Value.IsDeleted).Select(i => i.Value)]);

    public Task<long> LatestAsync(long userId, string appId, CancellationToken ct = default) => Task.FromResult(0L);

    public Task<long> WaitAsync(Actor actor, string appId, long since, TimeSpan timeout, CancellationToken ct = default) => Task.FromResult(since);

    public Task<IReadOnlyList<SyncWrite>> PushAsync(Actor actor, string appId, IReadOnlyList<SyncEntry> items, CancellationToken ct = default)
        => throw new NotSupportedException();

    public async Task<IReadOnlyList<SyncWrite>> ChangeAsync(Actor actor, string appId, Func<Task<IReadOnlyList<SyncEntry>>> change, CancellationToken ct = default)
    {
        Changes++;
        var stored = await change();
        foreach (var e in stored)
        {
            Items[(actor.UserId, appId, e.Collection, e.Key)] = e;
        }

        return [.. stored.Select(e => new SyncWrite(e.Collection, e.Key, 1, true))];
    }

    public Task<AppUsage> UsageAsync(long userId, string appId, CancellationToken ct = default)
        => Task.FromResult(new AppUsage(Items.Count(i => i.Key.User == userId && i.Key.App == appId), 10, null));

    public Task<AppUsage> TotalUsageAsync(string appId, CancellationToken ct = default) => Task.FromResult(new AppUsage(Items.Count(i => i.Key.App == appId), 10, null));

    public Task DeleteAsync(long userId, string appId, CancellationToken ct = default)
    {
        Deleted.Add((userId, appId));
        foreach (var key in Items.Keys.Where(k => k.User == userId && k.App == appId).ToList())
        {
            Items.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }

    public RouteGroupBuilder ForApp(IEndpointRouteBuilder routes, string appId, bool guests = false) => routes.MapGroup(string.Empty);

    public Actor ActorOf(HttpContext http) => Current ?? throw new InvalidOperationException("no device");

    /// <summary>Puts a record into the general sync as a device would have pushed it.</summary>
    public void Put(long user, string collection, string key, string? json, bool deleted = false)
        => Items[(user, DoModule.Id, collection, key)] = new SyncEntry(collection, key, json, null, DateTimeOffset.UtcNow, deleted, "Test", 1);
}

/// <summary>Databases of their own on the server of <c>MATDO_TEST_DB</c>.</summary>
public static class TestDb
{
    public static string? Admin => Environment.GetEnvironmentVariable("MATDO_TEST_DB") is { Length: > 0 } v ? v : null;

    public static string ConnectionTo(string database) => new NpgsqlConnectionStringBuilder(Admin!) { Database = database, Pooling = false }.ConnectionString;

    public static async Task<string> CreateAsync()
    {
        var database = "matdo_c_" + Guid.NewGuid().ToString("N")[..12];
        await using var c = new NpgsqlConnection(Admin);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", c);
        await cmd.ExecuteNonQueryAsync();
        return database;
    }

    public static async Task DropAsync(string database)
    {
        NpgsqlConnection.ClearAllPools();
        await using var c = new NpgsqlConnection(Admin);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", c);
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>A test that needs PostgreSQL; skipped without <c>MATDO_TEST_DB</c>.</summary>
public sealed class DbFactAttribute : FactAttribute
{
    public DbFactAttribute()
    {
        if (TestDb.Admin is null)
        {
            Skip = "MATDO_TEST_DB is not set (needs a PostgreSQL server).";
        }
    }
}
