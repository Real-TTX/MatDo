using MatDo.Data;
using MatDo.Data.Migrations;
using MatDo.Hosting;
using MatDo.Platform;
using MatDo.Services;
using MatDo.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Product;

/// <summary>
/// MatDo's data in its own schema (MatDesign docs/PRODUCT-MODULES.md section 2): the standalone MatDo's move (<see cref="MoveToMatdo"/>) gives exactly the schema that
/// MatDo.Web's own migrations make on an empty database (so both hosts run the same migrations from here on), and it moves a database of real shape without
/// losing a row, an id or a reference; back and forth.
/// </summary>
public sealed class MigrationTests
{
    /// <summary>The last migration of the standalone MatDo before the move.</summary>
    private const string BeforeMove = "20261210223052_ProjectView";

    private static readonly string[] Tables = MoveToMatdo.ProductTables;

    [DbFact]
    public async Task The_move_gives_exactly_the_schema_of_the_products_own_migrations()
    {
        var product = "matdo_m_" + Guid.NewGuid().ToString("N")[..12];
        var shell = "matdo_m_" + Guid.NewGuid().ToString("N")[..12];
        await TestDb.CreateAsync(product);
        await TestDb.CreateAsync(shell);
        try
        {
            await using (var db = ProductDb(product))
            {
                await db.Database.MigrateAsync();
            }

            await using (var accounts = ShellDb(shell))
            {
                await accounts.Database.MigrateAsync();
            }

            // after the move MatDo.Web's history has its Initial; its later migrations run as in any host
            await using (var db = ProductDb(shell))
            {
                Assert.Contains(MoveToMatdo.ProductInitial, await db.Database.GetAppliedMigrationsAsync());
                await db.Database.MigrateAsync();
                Assert.Equal(await AppliedAsync(product), await AppliedAsync(shell));
            }

            var expected = await SchemaAsync(product);
            var actual = await SchemaAsync(shell);
            Assert.Equal(expected.Except(actual).ToList(), actual.Except(expected).ToList());
            Assert.Equal(expected, actual);

            // the accounts stay in public, without the columns that moved to the person
            var userColumns = await TestDb.RowsAsync(TestDb.ConnectionTo(shell),
                "SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'User' ORDER BY column_name");
            Assert.DoesNotContain("DisplayName", userColumns);
            Assert.DoesNotContain("TimeZone", userColumns);
            Assert.Contains("PasswordHash", userColumns);
            Assert.Empty(await TestDb.RowsAsync(TestDb.ConnectionTo(shell),
                $"SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ({string.Join(", ", Tables.Select(t => $"'{t}'"))})"));
        }
        finally
        {
            await TestDb.DropAsync(product);
            await TestDb.DropAsync(shell);
        }
    }

    [DbFact]
    public async Task A_database_of_real_shape_moves_into_matdo_with_every_row_id_and_reference_and_back()
    {
        var database = "matdo_m_" + Guid.NewGuid().ToString("N")[..12];
        await TestDb.CreateAsync(database);
        var connection = TestDb.ConnectionTo(database);
        await using var host = ProductHost.Attach(database);
        await using (var accounts = ShellDb(database))
        {
            await accounts.GetService<IMigrator>().MigrateAsync(BeforeMove);
        }

        await TestDb.ExecuteAsync(connection, Sample);
        var before = await FingerprintsAsync(connection, "public");
        var people = await TestDb.RowsAsync(connection,
            """SELECT "Id", "DisplayName", "Email", "TimeZone", "Language", "AutoCreateProjects", "AutoCreateLabels", "ReminderMinutes", "DigestTime", "LastDigestDate" FROM public."User" ORDER BY "Id" """);

        // the move, then MatDo.Web's own migrations (nothing to do: its Initial is marked as done)
        await using (var accounts = ShellDb(database))
        {
            await accounts.Database.MigrateAsync();
        }

        await host.Services.MigrateMatDoAsync();
        Assert.Equal(before, await FingerprintsAsync(connection, "matdo"));
        Assert.Equal(["0"], await TestDb.RowsAsync(connection, """SELECT count(*) FROM matdo."Task" WHERE "DurationMinutes" IS NOT NULL OR "PlannedAt" IS NOT NULL"""));
        Assert.Equal(people, await TestDb.RowsAsync(connection,
            """SELECT "Id", "DisplayName", "Email", "TimeZone", "Language", "AutoCreateProjects", "AutoCreateLabels", "ReminderMinutes", "DigestTime", "LastDigestDate" FROM matdo."Person" ORDER BY "Id" """));
        Assert.Equal("BPublicKey | privatekey", (await TestDb.RowsAsync(connection, """SELECT "VapidPublicKey", "VapidPrivateKey" FROM matdo."Setting" """)).Single());

        // every reference to a person points to matdo."Person", the accounts' own tables still to public."User"
        var references = await TestDb.RowsAsync(connection, """
            SELECT t.relnamespace::regnamespace::text || '.' || t.relname || ' -> ' || f.relnamespace::regnamespace::text || '.' || f.relname
            FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid JOIN pg_class f ON f.oid = c.confrelid
            WHERE c.contype = 'f' AND f.relname IN ('User', 'Person') ORDER BY 1
            """);
        Assert.All(references.Where(r => r.StartsWith("matdo.", StringComparison.Ordinal)), r => Assert.EndsWith("-> matdo.Person", r));
        Assert.Contains("public.UserSession -> public.User", references);
        Assert.Contains("public.AppDevice -> public.User", references);
        Assert.Contains("public.AppDeviceCode -> public.User", references);
        Assert.Equal(11, references.Count(r => Tables.Any(t => r.StartsWith($"matdo.{t} ->", StringComparison.Ordinal)) && r.EndsWith("-> matdo.Person", StringComparison.Ordinal)));

        // and back (the emergency): MatDo.Web's later migrations first, then the move; the tables and the columns of the accounts as they were
        await using (var db = ProductDb(database))
        {
            await db.GetService<IMigrator>().MigrateAsync(MoveToMatdo.ProductInitial);
        }

        await using (var accounts = ShellDb(database))
        {
            await accounts.GetService<IMigrator>().MigrateAsync(BeforeMove);
        }

        Assert.Equal(before, await FingerprintsAsync(connection, "public"));
        Assert.Equal(people, await TestDb.RowsAsync(connection,
            """SELECT "Id", "DisplayName", "Email", "TimeZone", "Language", "AutoCreateProjects", "AutoCreateLabels", "ReminderMinutes", "DigestTime", "LastDigestDate" FROM public."User" ORDER BY "Id" """));

        await using (var accounts = ShellDb(database))
        {
            await accounts.Database.MigrateAsync();
        }

        await host.Services.MigrateMatDoAsync();
        Assert.Equal(before, await FingerprintsAsync(connection, "matdo"));

        // MatDo's own services work on the moved data: the team project for its member, the next id after the moved ones, the erasure through the new references
        var projects = await host.WithAsync(s => s.GetRequiredService<ProjectService>().ListAsync(2));
        Assert.Contains(projects, p => p.Name == "Wohnung" && p.TeamId == 1);
        Assert.Contains(projects, p => p.IsInbox);
        var open = await host.WithAsync(s => s.GetRequiredService<TaskService>().Visible(1).CountAsync(t => !t.IsCompleted));
        Assert.Equal(5, open);

        var id = await host.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var task = new TaskItem { ProjectId = 10, Content = "Nach dem Umzug" };
            db.Tasks.Add(task);
            await db.SaveChangesAsync();
            return task.Id;
        });
        Assert.True(id > 108, $"next id {id}");

        var export = await host.WithAsync(s => s.GetRequiredService<PersonDataService>().ExportAsync(1));
        Assert.Equal("Anna", export.Person!.DisplayName);
        Assert.Contains(export.Parts, p => p.Key == "teams");

        await host.WithAsync(async s =>
        {
            await s.GetRequiredService<PersonDataService>().EraseAsync(2);
            return 0;
        });
        Assert.Equal(0L, await TestDb.ScalarAsync(connection, """SELECT count(*) FROM matdo."TeamMember" WHERE "UserId" = 2"""));
        Assert.Equal(0L, await TestDb.ScalarAsync(connection, """SELECT count(*) FROM matdo."Person" WHERE "Id" = 2"""));
        Assert.Equal(1L, await TestDb.ScalarAsync(connection, """SELECT count(*) FROM matdo."Project" WHERE "Id" = 20"""));
        Assert.Equal(DBNull.Value, await TestDb.ScalarAsync(connection, """SELECT "AssigneeId" FROM matdo."Task" WHERE "Id" = 105"""));
    }

    /// <summary>The compose files' user is named like the schema (<c>matdo</c>), so PostgreSQL looks there first: up to 0.1.104 the second start failed.</summary>
    [DbFact]
    public async Task The_accounts_stay_in_public_when_the_user_is_named_like_the_schema()
    {
        const string move = "20261212153859_MoveToMatdo";
        var broken = "matdo_m_" + Guid.NewGuid().ToString("N")[..12];
        var fresh = "matdo_m_" + Guid.NewGuid().ToString("N")[..12];
        await TestDb.CreateAsync(broken);
        await TestDb.CreateAsync(fresh);
        try
        {
            // as 0.1.104 did it: the move is noted in MatDo's history, and the next start begins from scratch
            await using (var old = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(NamedLikeTheSchema(broken)).Options))
            {
                await old.Database.MigrateAsync();
            }

            Assert.Contains(move, await AppliedAsync(broken));
            await using (var old = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(NamedLikeTheSchema(broken)).Options))
            {
                var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => old.Database.MigrateAsync());
                Assert.Equal("42P07", error.SqlState);
            }

            // now: every start works, on the broken database and on a new one, and both histories are right
            foreach (var database in new[] { broken, fresh })
            {
                for (var start = 1; start <= 2; start++)
                {
                    await using (var accounts = Accounts(database))
                    {
                        await ShellDatabase.MigrateAccountsAsync(accounts);
                        Assert.Empty(await accounts.Database.GetPendingMigrationsAsync());
                    }

                    await using var db = ProductDb(database);
                    await db.Database.MigrateAsync();
                }

                Assert.DoesNotContain(move, await AppliedAsync(database));
                Assert.Contains(move, await TestDb.RowsAsync(TestDb.ConnectionTo(database), """SELECT "MigrationId" FROM public."__EFMigrationsHistory" """));
            }
        }
        finally
        {
            await TestDb.DropAsync(broken);
            await TestDb.DropAsync(fresh);
        }
    }

    private static string NamedLikeTheSchema(string database)
        => new Npgsql.NpgsqlConnectionStringBuilder(TestDb.ConnectionTo(database)) { SearchPath = "matdo,public" }.ConnectionString;

    private static AppDbContext Accounts(string database)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        ShellDatabase.UseAccounts(options, NamedLikeTheSchema(database));
        return new AppDbContext(options.Options);
    }

    private static MatDoDb ProductDb(string database)
    {
        var options = new DbContextOptionsBuilder<MatDoDb>();
        MatDoDb.Use(options, TestDb.ConnectionTo(database));
        return new MatDoDb(options.Options);
    }

    private static AppDbContext ShellDb(string database)
        => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(TestDb.ConnectionTo(database)).Options);

    private static Task<List<string>> AppliedAsync(string database)
        => TestDb.RowsAsync(TestDb.ConnectionTo(database), $"""SELECT "MigrationId" FROM matdo."{MatDoDb.HistoryTable}" ORDER BY 1""");

    /// <summary>The schema matdo as text: every column (type, null, default, identity), every constraint and every index – not the order of the columns.</summary>
    private static async Task<List<string>> SchemaAsync(string database)
        => [.. (await TestDb.RowsAsync(TestDb.ConnectionTo(database), """
            SELECT 'column ' || table_name || '.' || column_name || ' ' || data_type || coalesce('(' || character_maximum_length || ')', '')
                   || ' null=' || is_nullable || ' default=' || coalesce(column_default, '-') || ' identity=' || coalesce(identity_generation, '-')
            FROM information_schema.columns WHERE table_schema = 'matdo'
            UNION ALL
            SELECT 'constraint ' || conrelid::regclass::text || ' ' || conname || ' ' || pg_get_constraintdef(oid)
            FROM pg_constraint WHERE connamespace = 'matdo'::regnamespace
            UNION ALL
            SELECT 'index ' || indexname || ' ' || indexdef FROM pg_indexes WHERE schemaname = 'matdo'
            UNION ALL
            SELECT 'table ' || table_name FROM information_schema.tables WHERE table_schema = 'matdo'
            """)).Order(StringComparer.Ordinal)];

    /// <summary>Columns MatDo.Web's own migrations added since the move: they are empty in the moved rows and not part of what is compared.</summary>
    private const string AddedLater = "ARRAY['DurationMinutes', 'PlannedAt']";

    /// <summary>Every row of every product table in <paramref name="schema"/>, as text (counts, ids, values).</summary>
    private static async Task<Dictionary<string, string>> FingerprintsAsync(string connection, string schema)
    {
        var result = new Dictionary<string, string>();
        foreach (var table in Tables)
        {
            var rows = await TestDb.ScalarAsync(connection, $"""SELECT count(*) || ':' || coalesce(md5(string_agg((to_jsonb(t) - {AddedLater})::text, ',' ORDER BY "Id")), '-') FROM {schema}."{table}" t""");
            result[table] = (string)rows!;
        }

        return result;
    }

    /// <summary>
    /// A database of the shape of matdo.rltx.de before the move: three accounts (one switched off, one linked with MatIdentity), a session, a device of the API
    /// for apps and its sign-in, the key pair of the push, a team with two members, an inbox per person, personal, archived, nested and team projects,
    /// sections, tasks with sub-tasks, labels, a rule, a deadline, an assignee, check-offs (one of a gone account), the Putzplan, comments (one deleted),
    /// keywords, webhooks and a device for notifications.
    /// </summary>
    private const string Sample = """
        INSERT INTO "User" ("Id", "CreateDate", "UpdateDate", "UpdateState", "Email", "DisplayName", "PasswordHash", "Role", "IsActive", "TimeZone", "Language",
                            "AutoCreateProjects", "AutoCreateLabels", "FailedLogins", "Theme", "Scheme", "ReminderMinutes", "DigestTime", "LastDigestDate", "ExternalSubject") VALUES
            (1, '2026-10-20 08:00Z', '2026-12-11 08:00Z', 2, 'anna@example.com', 'Anna', 'hash-a', 1, true, 'Europe/Berlin', 'de', true, true, 0, 'dark', 'paper', 15, '07:30', '2026-12-11', NULL),
            (2, '2026-10-21 08:00Z', '2026-12-10 08:00Z', 1, 'ben@example.com', 'Ben Bauer', 'hash-b', 2, true, 'America/New_York', '', false, false, 1, 'system', 'standard', NULL, NULL, NULL, 'sub-ben'),
            (3, '2026-10-22 08:00Z', '2026-11-01 08:00Z', 2, 'gone@example.com', 'Gone', 'hash-c', 2, false, 'Europe/Berlin', 'en', false, true, 0, 'light', 'oled', 0, '08:00', NULL, NULL);
        SELECT setval(pg_get_serial_sequence('"User"', 'Id'), 3);

        INSERT INTO "SystemSetting" ("Id", "CreateDate", "UpdateDate", "RegistrationOpen", "PublicUrl", "VapidPublicKey", "VapidPrivateKey", "Look")
            VALUES (1, '2026-10-20 08:00Z', '2026-12-01 08:00Z', false, 'https://matdo.example.com', 'BPublicKey', 'privatekey', 'airy');
        INSERT INTO "UserSession" ("CreateDate", "UpdateDate", "Token", "UserId", "LastSeenDate", "ExpiresDate", "IsRevoked", "UserAgent")
            VALUES ('2026-12-11 08:00Z', '2026-12-11 08:00Z', 'a1b2c3d4-0000-0000-0000-000000000001', 1, '2026-12-11 08:00Z', '2027-02-01 08:00Z', false, 'Firefox');
        INSERT INTO "AppDevice" ("CreateDate", "UpdateDate", "UserId", "Client", "DeviceName", "TokenHash")
            VALUES ('2026-12-10 08:00Z', '2026-12-10 08:00Z', 1, 'matdo-ios', 'Annas iPhone', 'abc123');
        INSERT INTO "AppDeviceCode" ("CreateDate", "UpdateDate", "DeviceCodeHash", "UserCode", "Client", "DeviceName", "ExpiresDate", "State", "UserId")
            VALUES ('2026-12-10 08:00Z', '2026-12-10 08:00Z', 'def456', 'WXYZ-1234', 'matdo-ios', 'Annas iPhone', '2026-12-10 08:10Z', 1, 1);

        INSERT INTO "Team" ("Id", "CreateDate", "UpdateDate", "UpdateState", "Name", "Description", "Color") VALUES (1, '2026-11-01 08:00Z', '2026-11-01 08:00Z', 1, 'WG', 'Die Wohnung', '#d03d33');
        SELECT setval(pg_get_serial_sequence('"Team"', 'Id'), 1);
        INSERT INTO "TeamMember" ("Id", "CreateDate", "UpdateDate", "TeamId", "UserId", "Role") VALUES (1, '2026-11-01 08:00Z', '2026-11-01 08:00Z', 1, 1, 1), (2, '2026-11-02 08:00Z', '2026-11-02 08:00Z', 1, 2, 2);
        SELECT setval(pg_get_serial_sequence('"TeamMember"', 'Id'), 2);

        INSERT INTO "Project" ("Id", "CreateDate", "UpdateDate", "UpdateState", "OwnerId", "TeamId", "ParentId", "Name", "Color", "IsInbox", "IsFavorite", "IsArchived", "SortOrder", "View") VALUES
            (10, '2026-10-20 08:00Z', '2026-12-11 08:00Z', 1, 1, NULL, NULL, 'Inbox', '#246fe0', true, false, false, 0, 'list'),
            (11, '2026-10-21 08:00Z', '2026-12-10 08:00Z', 1, 2, NULL, NULL, 'Inbox', '#246fe0', true, false, false, 0, 'list'),
            (12, '2026-10-22 08:00Z', '2026-10-22 08:00Z', 1, 3, NULL, NULL, 'Inbox', '#246fe0', true, false, false, 0, 'list'),
            (13, '2026-10-25 08:00Z', '2026-12-11 08:00Z', 2, 1, NULL, NULL, 'Arbeit', '#808080', false, true, false, 1, 'board'),
            (14, '2026-10-26 08:00Z', '2026-12-01 08:00Z', 2, 1, NULL, 13, 'Kunde X', '#808080', false, false, false, 2, 'calendar'),
            (15, '2026-10-27 08:00Z', '2026-11-01 08:00Z', 2, 1, NULL, NULL, 'Alt', '#808080', false, false, true, 3, 'list'),
            (20, '2026-11-01 08:00Z', '2026-12-11 08:00Z', 1, 1, 1, NULL, 'Wohnung', '#299438', false, false, false, 4, 'list');
        SELECT setval(pg_get_serial_sequence('"Project"', 'Id'), 20);
        INSERT INTO "Section" ("Id", "CreateDate", "UpdateDate", "UpdateState", "ProjectId", "Name", "SortOrder") VALUES
            (30, '2026-10-25 08:00Z', '2026-10-25 08:00Z', 1, 13, 'Planung', 0), (31, '2026-10-25 08:00Z', '2026-10-25 08:00Z', 1, 13, 'Erledigen', 1), (32, '2026-11-01 08:00Z', '2026-11-01 08:00Z', 1, 20, 'Küche', 0);
        SELECT setval(pg_get_serial_sequence('"Section"', 'Id'), 32);
        INSERT INTO "Label" ("Id", "CreateDate", "UpdateDate", "UpdateState", "OwnerId", "Name", "Color", "IsFavorite", "SortOrder") VALUES
            (40, '2026-10-25 08:00Z', '2026-10-25 08:00Z', 1, 1, 'dringend', '#d03d33', true, 0), (41, '2026-10-26 08:00Z', '2026-10-26 08:00Z', 0, 1, 'alt', '#808080', false, 1), (42, '2026-11-02 08:00Z', '2026-11-02 08:00Z', 1, 2, 'einkauf', '#299438', false, 0);
        SELECT setval(pg_get_serial_sequence('"Label"', 'Id'), 42);

        INSERT INTO "Task" ("Id", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId", "UpdateState", "ProjectId", "SectionId", "ParentId", "Content", "Description", "Priority",
                            "DueDate", "DueTime", "Recurrence", "RecurrenceText", "DeadlineDate", "IsCompleted", "CompletedDate", "AssigneeId", "SortOrder", "Source", "RemindedFor", "ClientId") VALUES
            (100, '2026-11-01 08:00Z', 1, '2026-12-11 08:00Z', 1, 1, 10, NULL, NULL, 'Steuer machen', 'Belege sammeln', 1, '2026-12-12', '09:00', NULL, NULL, '2026-12-31', false, NULL, NULL, 0, 0, '2026-12-12 07:45Z', NULL),
            (101, '2026-11-01 08:00Z', 1, '2026-12-11 08:00Z', 1, 2, 13, 30, NULL, 'Angebot schreiben', NULL, 2, '2026-12-15', NULL, NULL, NULL, NULL, false, NULL, NULL, 0, 1, NULL, NULL),
            (102, '2026-11-01 08:00Z', 1, '2026-12-11 08:00Z', 1, 2, 13, 30, 101, 'Preise prüfen', NULL, 4, NULL, NULL, NULL, NULL, NULL, false, NULL, NULL, 0, 3, NULL, 'a1b2c3d4-0000-0000-0000-0000000000aa'),
            (103, '2026-11-01 08:00Z', 1, '2026-12-01 08:00Z', 1, 2, 14, NULL, NULL, 'Fertig', NULL, 4, NULL, NULL, NULL, NULL, NULL, true, '2026-12-01 10:00Z', NULL, 1, 0, NULL, NULL),
            (104, '2026-11-01 08:00Z', 1, '2026-12-02 08:00Z', 1, 0, 10, NULL, NULL, 'Gelöscht', NULL, 4, NULL, NULL, NULL, NULL, NULL, false, NULL, NULL, 2, 2, NULL, NULL),
            (105, '2026-11-02 08:00Z', 1, '2026-12-11 08:00Z', 2, 2, 20, 32, NULL, 'Bad putzen', NULL, 3, '2026-12-13', NULL, 'w:1:6', 'jeden Samstag', NULL, false, NULL, 2, 0, 1, NULL, NULL),
            (106, '2026-11-02 08:00Z', 2, '2026-12-11 08:00Z', 2, 1, 20, NULL, NULL, 'Milch kaufen', NULL, 4, '2026-12-12', NULL, NULL, NULL, NULL, false, NULL, NULL, 1, 3, NULL, NULL),
            (107, '2026-11-03 08:00Z', 2, '2026-11-03 08:00Z', 2, 1, 11, NULL, NULL, 'Bens eigene Aufgabe', NULL, 4, NULL, NULL, NULL, NULL, NULL, false, NULL, NULL, 0, 0, NULL, NULL),
            (108, '2026-11-04 08:00Z', 3, '2026-11-04 08:00Z', 3, 1, 12, NULL, NULL, 'Von Gone', NULL, 4, NULL, NULL, NULL, NULL, NULL, false, NULL, NULL, 0, 0, NULL, NULL);
        SELECT setval(pg_get_serial_sequence('"Task"', 'Id'), 108);
        INSERT INTO "TaskLabel" ("CreateDate", "UpdateDate", "TaskId", "LabelId") VALUES ('2026-11-01 08:00Z', '2026-11-01 08:00Z', 100, 40), ('2026-11-01 08:00Z', '2026-11-01 08:00Z', 101, 40), ('2026-11-01 08:00Z', '2026-11-01 08:00Z', 101, 41);
        INSERT INTO "TaskCompletion" ("CreateDate", "UpdateDate", "TaskId", "UserId", "AssigneeId", "CompletedAt", "DueDate", "NextDue") VALUES
            ('2026-12-06 10:00Z', '2026-12-06 10:00Z', 105, 1, 1, '2026-12-06 10:00Z', '2026-12-06', '2026-12-13'),
            ('2026-11-29 10:00Z', '2026-11-29 10:00Z', 105, NULL, 2, '2026-11-29 10:00Z', '2026-11-29', '2026-12-06'),
            ('2026-12-01 10:00Z', '2026-12-01 10:00Z', 103, 1, NULL, '2026-12-01 10:00Z', NULL, NULL);
        INSERT INTO "TaskRotation" ("CreateDate", "UpdateDate", "TaskId", "UserId", "SortOrder") VALUES ('2026-11-02 08:00Z', '2026-11-02 08:00Z', 105, 1, 0), ('2026-11-02 08:00Z', '2026-11-02 08:00Z', 105, 2, 1);
        INSERT INTO "TaskComment" ("CreateDate", "UpdateDate", "UpdateState", "TaskId", "AuthorId", "Text") VALUES
            ('2026-12-07 10:00Z', '2026-12-07 10:00Z', 1, 105, 2, 'Erledige ich morgen'), ('2026-12-08 10:00Z', '2026-12-09 10:00Z', 0, 100, 1, 'weg');
        INSERT INTO "UserKeyword" ("CreateDate", "UpdateDate", "UpdateState", "UserId", "Kind", "Word") VALUES
            ('2026-10-20 08:00Z', '2026-10-20 08:00Z', 1, 1, 1, 'Projekt'), ('2026-10-20 08:00Z', '2026-10-20 08:00Z', 1, 1, 2, 'Label'), ('2026-10-21 08:00Z', '2026-10-21 08:00Z', 1, 2, 1, 'Project');
        INSERT INTO "WebhookToken" ("CreateDate", "UpdateDate", "UpdateState", "UserId", "Name", "Token", "ProjectId", "IsActive", "LastUsedDate", "UseCount") VALUES
            ('2026-11-05 08:00Z', '2026-12-11 08:00Z', 2, 1, 'Kurzbefehle', 'b1b2c3d4-0000-0000-0000-000000000001', 13, true, '2026-12-11 08:00Z', 42);
        INSERT INTO "PushDevice" ("CreateDate", "UpdateDate", "UserId", "Endpoint", "P256dh", "Auth", "Name", "Language", "LastSentDate") VALUES
            ('2026-11-06 08:00Z', '2026-12-11 08:00Z', 1, 'https://web.push.apple.com/abc', 'p256', 'auth', 'iPhone · Safari', 'de', '2026-12-11 07:45Z');
        """;
}
