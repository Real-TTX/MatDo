using System.Text.Json;
using MatDo.Data;
using MatDo.Hosting;
using MatDo.Services.Import;
using MatDo.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using R = MatDo.Domain.Records;

namespace MatDo.Tests.Product;

/// <summary>
/// Moving a list of another store into MatDo (MatDesign docs/PRODUCT-MODULES.md section 5), on MatDo.Web alone with a fake host: everything comes over once,
/// with its old keys, and what cannot be kept is counted.
/// </summary>
public sealed class ListImportTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [DbFact]
    public async Task A_list_moves_once_with_its_old_keys_and_counts_what_it_cannot_keep()
    {
        await using var host = await ProductHost.CreateAsync();
        await host.Services.MigrateMatDoAsync();
        var anna = new DoPerson(7, "Anna", "anna@example.com", true);
        host.Host.People[7] = anna;

        var extra = new Dictionary<string, JsonElement> { ["rotation"] = JsonDocument.Parse("[\"x\"]").RootElement.Clone() };
        var list = new ListToImport(
            Projects:
            [
                new R.TaskProject { Id = "inbox", Name = "Eingang", IsInbox = true, View = "board", UpdatedAt = At, Sections = [new R.ProjectSection { Id = "s-in", Name = "Später" }] },
                new R.TaskProject { Id = "p-work", Name = "Arbeit", Color = "#246fe0", IsFavorite = true, UpdatedAt = At, View = "calendar",
                    Sections = [new R.ProjectSection { Id = "s1", Name = "Planung", SortOrder = 0 }, new R.ProjectSection { Id = "s2", Name = "Tun", SortOrder = 1 }] },
                new R.TaskProject { Id = "p-sub", Name = "Kunde", ParentId = "p-work", UpdatedAt = At, FormatVersion = 2 },
                new R.TaskProject { Id = "p-second-inbox", Name = "Inbox", IsInbox = true, UpdatedAt = At },
            ],
            Labels:
            [
                new R.TaskLabel { Id = "l1", Name = "dringend", Color = "#d03d33", UpdatedAt = At },
                new R.TaskLabel { Id = "l2", Name = "Dringend", UpdatedAt = At },
                new R.TaskLabel { Id = "l3", Name = "einkauf", UpdatedAt = At },
            ],
            Tasks:
            [
                new R.TaskItem { Id = "t1", ProjectId = "p-work", SectionId = "s1", Content = "Angebot", Priority = 1, DueDate = new DateOnly(2026, 12, 15), DueTime = new TimeOnly(9, 30),
                    Labels = ["l1", "l2", "missing"], CreatedAt = At, UpdatedAt = At,
                    Comments = [new R.TaskComment { Id = "c1", Author = "Anna", Text = new string('x', 12000), CreatedAt = At }] },
                new R.TaskItem { Id = "t2", ProjectId = "p-work", SectionId = "s-in", ParentId = "t1", Content = "Preise", CreatedAt = At, UpdatedAt = At },
                new R.TaskItem { Id = "t3", ProjectId = "p-second-inbox", Content = "In der zweiten Inbox", CreatedAt = At, UpdatedAt = At, Extra = extra },
                new R.TaskItem { Id = "t4", ProjectId = "gone", Content = "Ohne Projekt", Recurrence = "nonsense", RecurrenceText = "irgendwann", CreatedAt = At, UpdatedAt = At },
                new R.TaskItem { Id = "t5", ProjectId = "inbox", Content = "Bad putzen", Recurrence = "w:1:6", RecurrenceText = "jeden Samstag", DueDate = new DateOnly(2026, 12, 13),
                    CreatedAt = At, UpdatedAt = At, Source = "Mobile",
                    Completions = [new R.TaskCompletion { Id = "k1", At = At, By = "Anna", DueDate = new DateOnly(2026, 12, 6), NextDue = new DateOnly(2026, 12, 13) }] },
                new R.TaskItem { Id = "t6", ProjectId = "inbox", Content = "Erledigt ohne Haken", IsCompleted = true, CompletedAt = At.AddHours(1), CreatedAt = At, UpdatedAt = At },
                new R.TaskItem { Id = "t7", ProjectId = "inbox", ParentId = "t8", Content = "Kreis A", CreatedAt = At, UpdatedAt = At },
                new R.TaskItem { Id = "t8", ProjectId = "inbox", ParentId = "t7", Content = "Kreis B", CreatedAt = At, UpdatedAt = At },
                new R.TaskItem { Id = "6f0c2b1e-0000-4000-8000-0000000000aa", ProjectId = "inbox", Content = "Mit UUID", CreatedAt = At, UpdatedAt = At },
            ],
            Settings: new R.ListSettings { Keywords = new(StringComparer.OrdinalIgnoreCase) { ["project"] = ["Projekt", "Liste"], ["label"] = ["Tag"], ["unknown"] = ["x"] } },
            Unreadable: 2);

        var counts = await host.WithAsync(s => s.GetRequiredService<ListImportService>().ImportAsync(anna, "cloud", list));
        Assert.NotNull(counts);
        Assert.Equal((2, 3, 2, 9, 1, 1, 3), (counts.Projects, counts.Sections, counts.Labels, counts.Tasks, counts.Comments, counts.Completions, counts.Keywords));
        Assert.Equal((2, 1, 1, 1, 1, 1, 1), (counts.Unreadable, counts.UnknownFields, counts.NewerFormat, counts.TruncatedComments, counts.InvalidRules, counts.MergedLabels, counts.MadeCompletions));

        // a second time: nothing
        Assert.Null(await host.WithAsync(s => s.GetRequiredService<ListImportService>().ImportAsync(anna, "cloud", list)));

        await host.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var ids = (await s.GetRequiredService<ListImportService>().LegacyIdsAsync(7)).ToDictionary(l => (l.Kind, l.OldKey), l => l.NewId);
            Func<LegacyKind, string, long> Id = (kind, key) => ids[(kind, key)];
            var inbox = await db.Projects.SingleAsync(p => p.OwnerId == 7 && p.IsInbox);
            Assert.Equal(inbox.Id, Id(LegacyKind.Project, "inbox"));
            Assert.Equal(inbox.Id, Id(LegacyKind.Project, "p-second-inbox"));
            Assert.Equal("board", inbox.View);
            Assert.Equal(1, await db.Projects.CountAsync(p => p.OwnerId == 7 && p.IsInbox));

            var work = await db.Projects.SingleAsync(p => p.Id == Id(LegacyKind.Project, "p-work"));
            Assert.Equal(("Arbeit", "#246fe0", true, "calendar"), (work.Name, work.Color, work.IsFavorite, work.View));
            Assert.Equal(work.Id, (await db.Projects.SingleAsync(p => p.Id == Id(LegacyKind.Project, "p-sub"))).ParentId);

            var t1 = await db.Tasks.Include(t => t.Labels).SingleAsync(t => t.Id == Id(LegacyKind.Task, "t1"));
            Assert.Equal((work.Id, Id(LegacyKind.Section, "s1"), 1, new TimeOnly(9, 30)), (t1.ProjectId, t1.SectionId!.Value, t1.Priority, t1.DueTime!.Value));
            Assert.Single(t1.Labels);
            Assert.Equal(Id(LegacyKind.Label, "l2"), Id(LegacyKind.Label, "l1"));
            Assert.Equal(10000, (await db.Comments.SingleAsync(c => c.TaskId == t1.Id)).Text.Length);

            var t2 = await db.Tasks.SingleAsync(t => t.Id == Id(LegacyKind.Task, "t2"));
            Assert.Equal((t1.Id, (long?)null), (t2.ParentId!.Value, t2.SectionId));

            Assert.Equal(inbox.Id, (await db.Tasks.SingleAsync(t => t.Id == Id(LegacyKind.Task, "t3"))).ProjectId);
            var t4 = await db.Tasks.SingleAsync(t => t.Id == Id(LegacyKind.Task, "t4"));
            Assert.Equal((inbox.Id, (string?)null, (string?)null), (t4.ProjectId, t4.Recurrence, t4.RecurrenceText));

            var t5 = await db.Tasks.SingleAsync(t => t.Id == Id(LegacyKind.Task, "t5"));
            Assert.Equal(("w:1:6", TaskSource.Mobile), (t5.Recurrence, t5.Source));
            Assert.Null(t5.ClientId); // "t5" is no uuid
            var done5 = await db.TaskCompletions.SingleAsync(c => c.TaskId == t5.Id);
            Assert.Equal((7L, new DateOnly(2026, 12, 13)), (done5.UserId!.Value, done5.NextDue!.Value));

            var t6 = await db.Tasks.SingleAsync(t => t.Id == Id(LegacyKind.Task, "t6"));
            Assert.True(t6.IsCompleted);
            Assert.Equal(At.AddHours(1).UtcDateTime, (await db.TaskCompletions.SingleAsync(c => c.TaskId == t6.Id)).CompletedAt);

            // a task whose old key is a uuid keeps it as its clientId (a replayed create of the same task finds it)
            var uuid = await db.Tasks.SingleAsync(t => t.Id == Id(LegacyKind.Task, "6f0c2b1e-0000-4000-8000-0000000000aa"));
            Assert.Equal(Guid.Parse("6f0c2b1e-0000-4000-8000-0000000000aa"), uuid.ClientId);

            // a circle of parents gives no parent at all
            Assert.Null((await db.Tasks.SingleAsync(t => t.Id == Id(LegacyKind.Task, "t7"))).ParentId);

            Assert.Equal(["Liste", "Projekt", "Tag"], (await db.Keywords.Where(k => k.UserId == 7).Select(k => k.Word).ToListAsync()).Order(StringComparer.Ordinal));
            Assert.Equal("cloud", (await db.Imports.SingleAsync(i => i.PersonId == 7)).Source);
            return 0;
        });

        // the housekeeping forgets the old keys after 90 days
        Assert.Equal(0, await host.WithAsync(s => s.GetRequiredService<ListImportService>().ForgetAsync(DateTime.UtcNow.AddDays(89))));
        Assert.True(await host.WithAsync(s => s.GetRequiredService<ListImportService>().ForgetAsync(DateTime.UtcNow.AddDays(91))) >= 16);
    }
}
