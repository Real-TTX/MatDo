using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatDo.Data.Migrations
{
    /// <summary>
    /// MatDo's data moves into the schema <c>matdo</c>, once (MatDesign docs/PRODUCT-MODULES.md section 2): the product's tables move there as they are
    /// (<c>ALTER TABLE … SET SCHEMA</c>: rows, ids, identity sequences and indexes stay), the person of every account becomes a row of <c>matdo."Person"</c> with the
    /// same id (name, address, zone, language, the automatic projects and labels, reminders, digest – the columns leave <c>"User"</c>), the key pair of the push moves
    /// to <c>matdo."Setting"</c>, every reference to a person points to <c>matdo."Person"</c>, and MatDo.Web's own migration history starts in
    /// <c>matdo."__EFMigrationsHistory"</c> with its <c>Initial</c> as done: from here on both hosts run the same migrations of MatDo.Web. The accounts, sessions and
    /// devices stay in <c>public</c>. The tests compare the result with what MatDo.Web's <c>Initial</c> makes on an empty database (MigrationTests). Going back (an
    /// emergency) first takes MatDo.Web's own later migrations back to its <c>Initial</c>, then this one.
    /// </summary>
    public partial class MoveToMatdo : Migration
    {
        /// <summary>The tables of the product, in the order they move.</summary>
        public static readonly string[] ProductTables =
        [
            "Team", "Project", "Section", "Task", "Label", "TaskLabel", "TaskCompletion", "TaskRotation", "TaskComment", "UserKeyword", "TeamMember", "WebhookToken", "PushDevice",
        ];

        private static string TableList => string.Join(", ", ProductTables.Select(p => $"'{p}'"));

        /// <summary>The migration of MatDo.Web that this one stands for (its tables are made here, not there).</summary>
        public const string ProductInitial = "20261212153804_Initial";

        /// <summary>Every reference to a person: table, column, what a delete of the person does (as MatDo.Web's model says).</summary>
        private static readonly (string Table, string Column, ReferentialAction OnDelete)[] PersonReferences =
        [
            ("Label", "OwnerId", ReferentialAction.Cascade),
            ("PushDevice", "UserId", ReferentialAction.Cascade),
            ("UserKeyword", "UserId", ReferentialAction.Cascade),
            ("Project", "OwnerId", ReferentialAction.Restrict),
            ("TeamMember", "UserId", ReferentialAction.Cascade),
            ("WebhookToken", "UserId", ReferentialAction.Cascade),
            ("Task", "AssigneeId", ReferentialAction.SetNull),
            ("TaskComment", "AuthorId", ReferentialAction.Cascade),
            ("TaskCompletion", "AssigneeId", ReferentialAction.SetNull),
            ("TaskCompletion", "UserId", ReferentialAction.SetNull),
            ("TaskRotation", "UserId", ReferentialAction.Cascade),
        ];

        private static readonly string[] PersonColumns =
            ["DisplayName", "TimeZone", "Language", "AutoCreateProjects", "AutoCreateLabels", "ReminderMinutes", "DigestTime", "LastDigestDate"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: MatDoDb.Schema);

            // the references to the accounts go (they come back below, to the people)
            migrationBuilder.Sql(DropForeignKeys("public", "User"));

            foreach (var table in ProductTables)
            {
                migrationBuilder.Sql($"ALTER TABLE public.\"{table}\" SET SCHEMA {MatDoDb.Schema};");
            }

            // the people: exactly the table MatDo.Web's Initial makes, filled from the accounts (all of them: every reference must find its person)
            migrationBuilder.CreateTable(
                name: "Person",
                schema: MatDoDb.Schema,
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    TimeZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Language = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    AutoCreateProjects = table.Column<bool>(type: "boolean", nullable: false),
                    AutoCreateLabels = table.Column<bool>(type: "boolean", nullable: false),
                    ReminderMinutes = table.Column<int>(type: "integer", nullable: true),
                    DigestTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    LastDigestDate = table.Column<DateOnly>(type: "date", nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true),
                },
                constraints: table => table.PrimaryKey("PK_Person", x => x.Id));

            migrationBuilder.Sql("""
                INSERT INTO matdo."Person" ("Id", "DisplayName", "Email", "TimeZone", "Language", "AutoCreateProjects", "AutoCreateLabels", "ReminderMinutes", "DigestTime",
                                            "LastDigestDate", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId")
                SELECT "Id", "DisplayName", "Email", "TimeZone", "Language", "AutoCreateProjects", "AutoCreateLabels", "ReminderMinutes", "DigestTime",
                       "LastDigestDate", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId"
                FROM public."User";
                """);

            migrationBuilder.CreateTable(
                name: "Setting",
                schema: MatDoDb.Schema,
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    VapidPublicKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    VapidPrivateKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true),
                },
                constraints: table => table.PrimaryKey("PK_Setting", x => x.Id));

            migrationBuilder.Sql("""
                INSERT INTO matdo."Setting" ("Id", "VapidPublicKey", "VapidPrivateKey", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId")
                SELECT "Id", "VapidPublicKey", "VapidPrivateKey", "CreateDate", "CreateUserId", "UpdateDate", "UpdateUserId"
                FROM public."SystemSetting" WHERE "Id" = 1 AND "VapidPublicKey" IS NOT NULL;
                """);

            foreach (var (table, column, onDelete) in PersonReferences)
            {
                migrationBuilder.AddForeignKey(
                    name: $"FK_{table}_Person_{column}",
                    schema: MatDoDb.Schema,
                    table: table,
                    column: column,
                    principalSchema: MatDoDb.Schema,
                    principalTable: "Person",
                    principalColumn: "Id",
                    onDelete: onDelete);
            }

            foreach (var column in PersonColumns)
            {
                migrationBuilder.DropColumn(name: column, table: "User");
            }

            migrationBuilder.DropColumn(name: "VapidPrivateKey", table: "SystemSetting");
            migrationBuilder.DropColumn(name: "VapidPublicKey", table: "SystemSetting");

            // MatDo.Web's history starts with its Initial done: its tables are here now
            migrationBuilder.Sql($"""
                CREATE TABLE IF NOT EXISTS matdo."{MatDoDb.HistoryTable}" (
                    "MigrationId" character varying(150) NOT NULL,
                    "ProductVersion" character varying(32) NOT NULL,
                    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
                );
                INSERT INTO matdo."{MatDoDb.HistoryTable}" ("MigrationId", "ProductVersion") VALUES ('{ProductInitial}', '10.0.16') ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "VapidPublicKey", table: "SystemSetting", type: "character varying(100)", maxLength: 100, nullable: true);
            migrationBuilder.AddColumn<string>(name: "VapidPrivateKey", table: "SystemSetting", type: "character varying(100)", maxLength: 100, nullable: true);
            migrationBuilder.AddColumn<string>(name: "DisplayName", table: "User", type: "character varying(120)", maxLength: 120, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "TimeZone", table: "User", type: "character varying(64)", maxLength: 64, nullable: false, defaultValue: "Europe/Berlin");
            migrationBuilder.AddColumn<string>(name: "Language", table: "User", type: "character varying(5)", maxLength: 5, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<bool>(name: "AutoCreateProjects", table: "User", type: "boolean", nullable: false, defaultValue: false);
            migrationBuilder.AddColumn<bool>(name: "AutoCreateLabels", table: "User", type: "boolean", nullable: false, defaultValue: true);
            migrationBuilder.AddColumn<int>(name: "ReminderMinutes", table: "User", type: "integer", nullable: true);
            migrationBuilder.AddColumn<TimeOnly>(name: "DigestTime", table: "User", type: "time without time zone", nullable: true);
            migrationBuilder.AddColumn<DateOnly>(name: "LastDigestDate", table: "User", type: "date", nullable: true);

            migrationBuilder.Sql("""
                UPDATE public."User" u SET "DisplayName" = p."DisplayName", "TimeZone" = p."TimeZone", "Language" = p."Language",
                    "AutoCreateProjects" = p."AutoCreateProjects", "AutoCreateLabels" = p."AutoCreateLabels", "ReminderMinutes" = p."ReminderMinutes",
                    "DigestTime" = p."DigestTime", "LastDigestDate" = p."LastDigestDate"
                FROM matdo."Person" p WHERE p."Id" = u."Id";
                UPDATE public."SystemSetting" s SET "VapidPublicKey" = m."VapidPublicKey", "VapidPrivateKey" = m."VapidPrivateKey"
                FROM matdo."Setting" m WHERE m."Id" = s."Id";
                """);

            migrationBuilder.Sql(DropForeignKeys(MatDoDb.Schema, "Person"));
            foreach (var table in ProductTables)
            {
                migrationBuilder.Sql($"ALTER TABLE {MatDoDb.Schema}.\"{table}\" SET SCHEMA public;");
            }

            foreach (var (table, column, onDelete) in PersonReferences)
            {
                migrationBuilder.AddForeignKey(
                    name: $"FK_{table}_User_{column}",
                    table: table,
                    column: column,
                    principalTable: "User",
                    principalColumn: "Id",
                    onDelete: onDelete);
            }

            migrationBuilder.DropTable(name: "Person", schema: MatDoDb.Schema);
            migrationBuilder.DropTable(name: "Setting", schema: MatDoDb.Schema);
            migrationBuilder.Sql($"DROP TABLE IF EXISTS matdo.\"{MatDoDb.HistoryTable}\";");
        }

        /// <summary>Drops every foreign key of the product's tables (<see cref="ProductTables"/>, wherever they are) that points to <paramref name="schema"/>.<paramref name="table"/>;
        /// the keys of the accounts' own tables (sessions, devices) stay.</summary>
        private static string DropForeignKeys(string schema, string table)
        {
            var target = schema + ".\"" + table + "\"";
            return """
                DO $$
                DECLARE r record;
                BEGIN
                    FOR r IN
                        SELECT n.nspname AS owner_schema, t.relname AS owner_table, c.conname
                        FROM pg_constraint c
                        JOIN pg_class t ON t.oid = c.conrelid
                        JOIN pg_namespace n ON n.oid = t.relnamespace
                        WHERE c.contype = 'f' AND c.confrelid = 'TARGET'::regclass
                          AND n.nspname IN ('public', 'SCHEMA') AND t.relname IN (TABLES)
                    LOOP
                        EXECUTE format('ALTER TABLE %I.%I DROP CONSTRAINT %I', r.owner_schema, r.owner_table, r.conname);
                    END LOOP;
                END $$;
                """.Replace("TARGET", target).Replace("SCHEMA", MatDoDb.Schema).Replace("TABLES", TableList);
        }
    }
}
