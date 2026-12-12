using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using MatCloud.Modules;
using MatDo.Data;
using MatDo.Domain.Records;
using TaskItem = MatDo.Domain.Records.TaskItem;
using TaskLabel = MatDo.Domain.Records.TaskLabel;
using MatDo.Hosting;
using MatDo.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MatDo.CloudModule.Tests;

/// <summary>
/// The adapter MatDo.CloudModule against MatCloud's contract (MatCloud.Modules) with the host's services as fakes: it translates MatCloud's actor and accounts
/// into MatDo's, brings MatDo's storage, moves the old items of /Do once, answers usage and erasure, serves MatDo's pages under /Do and leads the old addresses
/// there. What MatDo does with the data is MatDo.Web's (its own tests).
/// </summary>
public sealed class DoModuleTests
{
    private static readonly CloudAccount Anna = new(7, "anna@example.com", "Anna Bauer", false, true);

    private static readonly CloudAccount Ben = new(8, "ben@example.com", "Ben", false, true);

    [Fact]
    public void The_adapter_references_nothing_of_MatCloud_but_the_contract_of_major_1()
    {
        var references = typeof(DoModule).Assembly.GetReferencedAssemblies();
        var matcloud = references.Where(a => a.Name!.StartsWith("MatCloud", StringComparison.Ordinal)).ToList();
        var contract = Assert.Single(matcloud);
        Assert.Equal(ModuleSdk.AssemblyName, contract.Name);
        Assert.Equal(ModuleSdk.Major, contract.Version!.Major);
        Assert.Contains(references, a => a.Name == "MatDo.Web");
    }

    [Fact]
    public void The_module_is_the_app_do_at_Do_with_its_own_storage_and_only_libraries_in_the_general_sync()
    {
        var module = new DoModule();
        Assert.Equal(("do", "/Do", "check-square", "Aufgaben", "_DoCloudMenu"), (module.AppId, module.Home, module.Icon, module.MenuTitle, module.MenuPartial));
        Assert.False(((ICloudModule)module).UsesGeneralSync);
        Assert.Equal(["libraries"], module.SyncCollections);
        Assert.Equal([typeof(MatDoDb)], module.DbContexts);

        // its stylesheet is MatDo.Web's own file (the host refuses anything but /_content/<assembly>/)
        var css = Assert.Single(((ICloudModule)module).Stylesheets);
        Assert.StartsWith("/_content/MatDo.Web/", css);
        Assert.True(File.Exists(Path.Combine(Root(), "src", "MatDo.Web", "wwwroot", css["/_content/MatDo.Web/".Length..])), css);
    }

    [Fact]
    public void MatCloud_s_actor_becomes_MatDo_s_and_its_accounts_MatDo_s_people()
    {
        var shell = new FakeCloud("Host=unused");
        var browser = CloudDoHost.Translate(new Actor(7, IsAdmin: true), shell)!;
        Assert.Equal((7L, true, DoChannel.Browser, (long?)null, "de", "Europe/Berlin"), (browser.PersonId, browser.IsAdmin, browser.Channel, browser.DeviceId, browser.Language, browser.TimeZone));

        var device = CloudDoHost.Translate(new Actor(7, false, DeviceId: 42, DeviceName: "Annas iPhone", App: "do"), shell)!;
        Assert.Equal((DoChannel.Device, (long?)42, "Annas iPhone"), (device.Channel, device.DeviceId, device.DeviceClient));
        Assert.Null(CloudDoHost.Translate(null, shell));

        Assert.Equal(new DoPerson(7, "Anna Bauer", "anna@example.com", true), CloudDoHost.Person(Anna));
    }

    [DbFact]
    public async Task The_module_brings_MatDo_on_the_host_s_database_finds_team_members_through_the_host_and_moves_the_old_items_once()
    {
        var database = await TestDb.CreateAsync();
        try
        {
            var cloud = new FakeCloud(TestDb.ConnectionTo(database)) { Current = new Actor(7, false) };
            cloud.Accounts[7] = Anna;
            cloud.Accounts[8] = Ben;
            await using var services = Services(cloud);
            await services.MigrateMatDoAsync();

            // the host's answers through the seam
            await using (var scope = services.CreateAsyncScope())
            {
                var host = scope.ServiceProvider.GetRequiredService<IDoHost>();
                Assert.IsType<CloudDoHost>(host);
                Assert.Equal((7L, "/Do", "_Layout"), (host.Actor!.PersonId, host.BasePath, host.Layout));
                Assert.Equal("https://cloud.example.com", await host.PublicUrlAsync());
                Assert.Equal(8, (await host.FindPersonAsync("BEN@example.com")).Person!.Id);
                Assert.Null((await host.FindPersonAsync("nobody")).Person);
                Assert.Equal(["Anna Bauer", "Ben"], (await host.PeopleAsync([7, 8, 99])).Select(p => p.DisplayName).Order());
                Assert.Equal("matdo", scope.ServiceProvider.GetRequiredService<MatDoDb>().Model.GetDefaultSchema());
            }

            // the items of the old /Do, as devices and the old pages wrote them
            Put(cloud, "projects", new TaskProject { Id = "inbox", Name = "Eingang", IsInbox = true, UpdatedAt = DateTimeOffset.UtcNow });
            Put(cloud, "projects", new TaskProject { Id = "p1", Name = "Garten", UpdatedAt = DateTimeOffset.UtcNow, Sections = [new ProjectSection { Id = "s1", Name = "Beete" }] });
            Put(cloud, "labels", new TaskLabel { Id = "l1", Name = "draußen", UpdatedAt = DateTimeOffset.UtcNow });
            Put(cloud, "tasks", new TaskItem { Id = "t1", ProjectId = "p1", SectionId = "s1", Content = "Rasen mähen", Labels = ["l1"], CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            Put(cloud, "tasks", new TaskItem { Id = "t2", ProjectId = "inbox", Content = "Milch", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            cloud.Put(7, "tasks", "t3", null, deleted: true);
            cloud.Put(7, "tasks", "t4", "{ not json");
            cloud.Put(7, "tasks", "t5", JsonSerializer.Serialize(new TaskItem { Id = "other-key", Content = "x" }, RecordFormat.Options));
            Put(cloud, "settings", new ListSettings { Keywords = new(StringComparer.OrdinalIgnoreCase) { ["project"] = ["Liste"] } }, ListSettings.SettingsId);
            cloud.Put(7, "libraries", "lib1", "{\"name\":\"Büro\"}");

            await using (var scope = services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<PeopleService>().EnsureAsync(CloudDoHost.Person(Anna));
                var import = scope.ServiceProvider.GetRequiredService<DoImport>();
                var list = await import.ReadAsync(cloud.Current, default);
                Assert.Equal((2, 1, 2, 2), (list.Projects.Count, list.Labels.Count, list.Tasks.Count, list.Unreadable));
                await import.RunAsync(cloud.Current, CloudDoHost.Person(Anna), default);
                await import.RunAsync(cloud.Current, CloudDoHost.Person(Anna), default);
            }

            Assert.Equal(1, cloud.Changes);
            Assert.True(cloud.Items.ContainsKey((7, "do", "tasks", "t1")), "the old items stay as they are");
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<MatDoDb>();
                var mow = await db.Tasks.Include(t => t.Labels).SingleAsync(t => t.Content == "Rasen mähen");
                Assert.Equal("Garten", (await db.Projects.SingleAsync(p => p.Id == mow.ProjectId)).Name);
                Assert.Single(mow.Labels);
                Assert.Equal(["Liste"], await db.Keywords.Where(k => k.UserId == 7).Select(k => k.Word).ToListAsync());
                var newId = await scope.ServiceProvider.GetRequiredService<Services.Import.ListImportService>().NewIdAsync(7, LegacyKind.Task, "t1");
                Assert.Equal(mow.Id, newId);

                // usage: MatDo's rows plus the items the general sync keeps; erasure: MatDo's erasure and the app's items there
                var module = new DoModule();
                var usage = await module.UsageAsync(scope.ServiceProvider, 7, default);
                Assert.True(usage.Items >= 6, $"usage {usage.Items}");
                await module.DeleteDataAsync(scope.ServiceProvider, 7, default);
                Assert.False(await db.People.AnyAsync(p => p.Id == 7));
                Assert.Contains((7L, "do"), cloud.Deleted);
            }
        }
        finally
        {
            await TestDb.DropAsync(database);
        }
    }

    [DbFact]
    public async Task MatDo_s_pages_live_under_Do_and_the_old_addresses_lead_there()
    {
        var database = await TestDb.CreateAsync();
        try
        {
            var cloud = new FakeCloud(TestDb.ConnectionTo(database)) { Current = new Actor(7, false) };
            cloud.Accounts[7] = Anna;
            var module = new DoModule();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            AddCloud(builder.Services, cloud);
            module.AddServices(builder.Services);
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, SignedIn>("test", null);
            builder.Services.AddAuthorization();
            builder.Services.AddRateLimiter(_ => { });
            // MatCloud finds MatDo.Web as a dependency of the adapter package; the test host names it
            builder.Services.AddRazorPages(o => module.ConfigurePages(o.Conventions)).AddApplicationPart(typeof(MatDoWeb).Assembly);
            await using var app = builder.Build();
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseRateLimiter();
            module.MapEndpoints(app);
            app.MapRazorPages();
            await app.Services.MigrateMatDoAsync();
            await app.StartAsync();

            var links = app.Services.GetRequiredService<LinkGenerator>();
            Assert.Equal("/Do/Today", links.GetPathByPage("/Today"));
            Assert.Equal("/Do/Projects/View?id=5", links.GetPathByPage("/Projects/View", values: new { id = 5 }));
            Assert.Equal("/Do/Account/Keywords", links.GetPathByPage("/Account/Keywords/Index"));

            // an old project moved into MatDo leads to its page, an unknown one to the list
            long projectId;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var counts = await scope.ServiceProvider.GetRequiredService<Services.Import.ListImportService>().ImportAsync(CloudDoHost.Person(Anna), DoImport.Source,
                    new Services.Import.ListToImport([new TaskProject { Id = "guid-1", Name = "Garten", UpdatedAt = DateTimeOffset.UtcNow }], [], [], null));
                Assert.NotNull(counts);
                projectId = (await scope.ServiceProvider.GetRequiredService<MatDoDb>().Projects.SingleAsync(p => p.Name == "Garten")).Id;
            }

            var client = app.GetTestClient();
            async Task<string?> Where(string url)
            {
                var response = await client.GetAsync(url);
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                return response.Headers.Location?.OriginalString;
            }

            Assert.Equal($"/Do/Projects/View?id={projectId}&cal=week", await Where("/Do/Project?id=guid-1&cal=week"));
            Assert.Equal("/Do/Projects", await Where("/Do/Project?id=unknown"));
            Assert.Equal("/Do/Today", await Where("/Do"));
            Assert.Equal("/Do/Tasks?q=Milch", await Where("/Do/Search?q=Milch"));
            Assert.Equal("/Do/Tasks/Completed?page=2", await Where("/Do/Completed?page=2"));
            Assert.Equal("/Do/Today?qa=qa-today#qa-today", await Where("/Do/Add?returnUrl=%2FDo"));

            // MatDo speaks the host's language (MatCloud: German) on its endpoints
            var parse = await client.GetStringAsync("/live/do/parse?text=" + Uri.EscapeDataString("Steuer morgen p1"));
            Assert.Contains("Morgen", parse);

            // the app API under /api/v1/do with MatDo's own rate limit registered by the adapter (a host without it would answer 500)
            cloud.Current = new Actor(7, false, DeviceId: 1, DeviceName: "ANNA-PC", App: "do");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/do/me")).StatusCode);
            await app.StopAsync();
        }
        finally
        {
            await TestDb.DropAsync(database);
        }
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatDo.slnx")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }

    private static void Put<T>(FakeCloud cloud, string collection, T record, string? key = null) where T : class
        => cloud.Put(7, collection, key ?? ((ITaskRecord)record).Id, JsonSerializer.Serialize(record, RecordFormat.Options));

    private static void AddCloud(IServiceCollection services, FakeCloud cloud)
    {
        services.AddSingleton(cloud);
        services.AddSingleton<ICloudAccounts>(cloud);
        services.AddSingleton<ICloudAppSwitch>(cloud);
        services.AddSingleton<IModuleShell>(cloud);
        services.AddSingleton<IModuleDatabase>(cloud);
        services.AddSingleton<IGeneralSync>(cloud);
        services.AddSingleton<IDeviceRoutes>(cloud);
    }

    private static ServiceProvider Services(FakeCloud cloud)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        AddCloud(services, cloud);
        new DoModule().AddServices(services);
        return services.BuildServiceProvider();
    }

    /// <summary>Every request is signed in (MatCloud's cookie in the real host).</summary>
    private sealed class SignedIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "test")), "test")));
    }
}
