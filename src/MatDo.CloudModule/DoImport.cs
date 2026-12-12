using System.Text.Json;
using MatCloud.Modules;
using MatDo.Domain.Records;
using MatDo.Hosting;
using MatDo.Services.Import;

namespace MatDo.CloudModule;

/// <summary>
/// Moves the items of the old <c>/Do</c> (the general sync of the app <c>do</c>: <c>projects</c>, <c>labels</c>, <c>tasks</c>, <c>settings</c>) into MatDo, once per
/// account (MatDesign docs/PRODUCT-MODULES.md section 5). It reads them under the lock of the account's stream (<see cref="IGeneralSync.ChangeAsync"/>), so no
/// device pushes in between, hands the records to MatDo's <see cref="ListImportService"/> (one transaction, old keys kept) and writes nothing back: the old items
/// stay as they are, read only (the module's <see cref="DoModule.SyncCollections"/> take pushes only into <c>libraries</c>), until MatCloud's housekeeping
/// removes them. It runs at the first visit of an account (page or device), because the contract names no list of the accounts with items; a failure is
/// logged and tried again at the next visit.
/// </summary>
public sealed class DoImport(IGeneralSync sync, ListImportService imports, ILogger<DoImport> logger)
{
    /// <summary>The source MatDo remembers the old keys under.</summary>
    public const string Source = "cloud";

    /// <summary>The one collection of the general sync the app keeps (the person's other lists, never MatDo data).</summary>
    public const string Libraries = "libraries";

    public async Task RunAsync(Actor actor, DoPerson person, CancellationToken ct)
    {
        if (await imports.DoneAsync(person.Id, Source, ct))
        {
            return;
        }

        try
        {
            ImportCounts? counts = null;
            await sync.ChangeAsync(actor, DoModule.Id, async () =>
            {
                var list = await ReadAsync(actor, ct);
                counts = await imports.ImportAsync(person, Source, list, ct);
                return [];
            }, ct);

            if (counts is not null)
            {
                logger.LogInformation("MatDo: the items of account {Account} moved into MatDo: {Counts}", person.Id, JsonSerializer.Serialize(counts));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "MatDo: moving the items of account {Account} failed; it is tried again at the next visit", person.Id);
        }
    }

    /// <summary>The records of the app's items as the old module read them (DoList): tombstones, empty, unreadable items and items whose id is not their key are left.</summary>
    public async Task<ListToImport> ReadAsync(Actor actor, CancellationToken ct)
    {
        var unreadable = 0;
        async Task<List<T>> Of<T>(string collection) where T : class
        {
            var result = new List<T>();
            foreach (var item in await sync.ItemsAsync(actor, DoModule.Id, collection, ct))
            {
                if (Parse<T>(item) is { } record)
                {
                    result.Add(record);
                }
                else
                {
                    unreadable++;
                }
            }

            return result;
        }

        var projects = await Of<TaskProject>("projects");
        var labels = await Of<TaskLabel>("labels");
        var tasks = await Of<TaskItem>("tasks");
        var settings = (await Of<ListSettings>("settings")).FirstOrDefault(s => s.Id == ListSettings.SettingsId);
        return new ListToImport(projects, labels, tasks, settings, unreadable);
    }

    /// <summary>One item as a record; null when it is a tombstone, empty, not readable, or its id is not its key.</summary>
    public static T? Parse<T>(SyncEntry item) where T : class
    {
        if (item.IsDeleted || string.IsNullOrEmpty(item.Data))
        {
            return null;
        }

        try
        {
            var record = JsonSerializer.Deserialize<T>(item.Data, RecordFormat.Options);
            var id = record switch
            {
                ITaskRecord r => r.Id,
                ListSettings s => s.Id,
                _ => null,
            };
            return id == item.Key ? record : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException)
        {
            return null;
        }
    }
}
