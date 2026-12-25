using MatDo.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MatDo.Data;

/// <summary>
/// MatDo's own database (PostgreSQL), in the schema <c>matdo</c> with its own migration history (<c>matdo.__EFMigrationsHistory</c>), on the connection the host gives
/// (<see cref="Hosting.IDoHost.ConnectionString"/>): the standalone MatDo and MatCloud run exactly these migrations. No account, no session: a person is a row of
/// <see cref="Person"/> with the host's id (MatDesign docs/PRODUCT-MODULES.md section 2). Tables are PascalCase and singular, the key is always <c>Id</c> (BIGINT), every record has CreateDate, CreateUserId, UpdateDate and UpdateUserId
/// (filled in <see cref="SaveChangesAsync(bool, CancellationToken)"/>), and a record with an <c>UpdateState</c> is deleted softly (0 = deleted, 1 = created, 2 = updated).
/// </summary>
public sealed class MatDoDb(DbContextOptions<MatDoDb> options, CurrentPerson? current = null, LiveService? live = null) : DbContext(options)
{
    /// <summary>The schema of every table of MatDo, and of its migration history.</summary>
    public const string Schema = "matdo";

    /// <summary>The table of the migration history (in <see cref="Schema"/>).</summary>
    public const string HistoryTable = "__EFMigrationsHistory";

    /// <summary>MatDo's database on <paramref name="connection"/>: PostgreSQL with the history of its own migrations in the schema <c>matdo</c>.</summary>
    public static DbContextOptionsBuilder Use(DbContextOptionsBuilder options, string connection)
        => options.UseNpgsql(connection, x => x.MigrationsHistoryTable(HistoryTable, Schema));

    public DbSet<Person> People => Set<Person>();

    public DbSet<UserKeyword> Keywords => Set<UserKeyword>();

    public DbSet<Team> Teams => Set<Team>();

    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<Section> Sections => Set<Section>();

    public DbSet<TaskItem> Tasks => Set<TaskItem>();

    public DbSet<Label> Labels => Set<Label>();

    public DbSet<TaskLabel> TaskLabels => Set<TaskLabel>();

    public DbSet<TaskRotation> TaskRotations => Set<TaskRotation>();

    public DbSet<TaskCompletion> TaskCompletions => Set<TaskCompletion>();

    public DbSet<TaskComment> Comments => Set<TaskComment>();

    public DbSet<TaskAttachment> Attachments => Set<TaskAttachment>();

    public DbSet<TaskAttachmentContent> AttachmentContents => Set<TaskAttachmentContent>();

    public DbSet<WebhookToken> Webhooks => Set<WebhookToken>();

    public DbSet<DoSetting> Settings => Set<DoSetting>();

    public DbSet<ListImport> Imports => Set<ListImport>();

    public DbSet<LegacyId> LegacyIds => Set<LegacyId>();

    public DbSet<PushDevice> PushDevices => Set<PushDevice>();


    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema(Schema);

        b.Entity<Person>(e =>
        {
            e.ToTable("Person");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.DisplayName).HasMaxLength(120);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.Language).HasMaxLength(5);
        });

        b.Entity<DoSetting>(e =>
        {
            e.ToTable("Setting");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.VapidPublicKey).HasMaxLength(100);
            e.Property(x => x.VapidPrivateKey).HasMaxLength(100);
        });

        b.Entity<UserKeyword>(e =>
        {
            e.ToTable("UserKeyword");
            e.HasIndex(x => x.UserId);
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Word).HasMaxLength(40);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<ListImport>(e =>
        {
            e.ToTable("ListImport");
            e.HasIndex(x => new { x.PersonId, x.Source }).IsUnique();
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Source).HasMaxLength(40);
        });

        b.Entity<LegacyId>(e =>
        {
            e.ToTable("LegacyId");
            e.HasIndex(x => new { x.PersonId, x.Source, x.Kind, x.OldKey }).IsUnique();
            e.HasIndex(x => x.CreateDate);
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Source).HasMaxLength(40);
            e.Property(x => x.OldKey).HasMaxLength(100);
        });

        b.Entity<Team>(e =>
        {
            e.ToTable("Team");
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Color).HasMaxLength(7);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<TeamMember>(e =>
        {
            e.ToTable("TeamMember");
            e.HasIndex(x => new { x.TeamId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.Team).WithMany(t => t.Members).HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Project>(e =>
        {
            e.ToTable("Project");
            e.HasIndex(x => new { x.OwnerId, x.TeamId });
            e.HasIndex(x => x.TeamId);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Team).WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Color).HasMaxLength(7);
            e.Property(x => x.View).HasMaxLength(16).HasDefaultValue(ProjectViews.List);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<Section>(e =>
        {
            e.ToTable("Section");
            e.HasIndex(x => x.ProjectId);
            e.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<TaskItem>(e =>
        {
            e.ToTable("Task");
            e.HasIndex(x => new { x.ProjectId, x.IsCompleted });
            e.HasIndex(x => x.DueDate);
            e.HasIndex(x => x.ParentId);
            e.HasIndex(x => x.AssigneeId);
            e.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Section).WithMany().HasForeignKey(x => x.SectionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Assignee).WithMany().HasForeignKey(x => x.AssigneeId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Content).HasMaxLength(500);
            e.Property(x => x.Description).HasMaxLength(10000);
            e.Property(x => x.Recurrence).HasMaxLength(60);
            e.Property(x => x.RecurrenceText).HasMaxLength(120);
            e.Property(x => x.PlannedAt).HasColumnType("timestamp without time zone");
            e.HasIndex(x => new { x.CreateUserId, x.ClientId }).IsUnique().HasFilter("\"ClientId\" IS NOT NULL");
            e.HasIndex(x => x.UpdateDate);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<Label>(e =>
        {
            e.ToTable("Label");
            e.HasIndex(x => new { x.OwnerId, x.Name }).IsUnique().HasFilter("\"UpdateState\" <> 0");
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Color).HasMaxLength(7);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<TaskLabel>(e =>
        {
            e.ToTable("TaskLabel");
            e.HasIndex(x => new { x.TaskId, x.LabelId }).IsUnique();
            e.HasIndex(x => x.LabelId);
            e.HasOne(x => x.Task).WithMany(t => t.Labels).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Label).WithMany().HasForeignKey(x => x.LabelId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TaskCompletion>(e =>
        {
            e.ToTable("TaskCompletion");
            e.HasIndex(x => new { x.TaskId, x.CompletedAt });
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.AssigneeId);
            e.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Assignee).WithMany().HasForeignKey(x => x.AssigneeId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TaskRotation>(e =>
        {
            e.ToTable("TaskRotation");
            e.HasIndex(x => new { x.TaskId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.Task).WithMany(t => t.Rotations).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TaskComment>(e =>
        {
            e.ToTable("TaskComment");
            e.HasIndex(x => x.TaskId);
            e.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Text).HasMaxLength(TaskComment.MaxLength);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<TaskAttachment>(e =>
        {
            e.ToTable("TaskAttachment");
            e.HasIndex(x => x.TaskId);
            e.HasIndex(x => x.AuthorId);
            e.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(MatDo.Domain.Records.AttachmentRules.MaxNameLength);
            e.Property(x => x.ContentType).HasMaxLength(200);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<TaskAttachmentContent>(e =>
        {
            e.ToTable("TaskAttachmentContent");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasOne<TaskAttachment>().WithOne(x => x.Content).HasForeignKey<TaskAttachmentContent>(x => x.Id).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<WebhookToken>(e =>
        {
            e.ToTable("WebhookToken");
            e.HasIndex(x => x.Token).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<PushDevice>(e =>
        {
            e.ToTable("PushDevice");
            e.HasIndex(x => x.Endpoint).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Endpoint).HasMaxLength(1000);
            e.Property(x => x.P256dh).HasMaxLength(200);
            e.Property(x => x.Auth).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Language).HasMaxLength(10);
        });

    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var touched = Stamp();
        var count = base.SaveChanges(acceptAllChangesOnSuccess);
        Touch(touched);
        return count;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var touched = Stamp();
        var count = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        await TouchAsync(touched, cancellationToken);
        return count;
    }

    /// <summary>
    /// What a save changed below a task or a project: a label, comment, check-off or rotation raises the <c>UpdateDate</c> of its task, a section the one of its
    /// project – the change feed of the apps (<c>GET /api/apps/v1/changes</c>) finds them by that date. The open apps of the people who see it are told (LiveService).
    /// </summary>
    private sealed record Touched(DateTime Now, HashSet<long> Tasks, HashSet<long> Projects, HashSet<long> ChangedProjects, HashSet<long> Owners);

    private void Touch(Touched? touched)
    {
        if (touched is null)
        {
            return;
        }

        if (touched.Tasks.Count > 0)
        {
            Tasks.IgnoreQueryFilters().Where(t => touched.Tasks.Contains(t.Id)).ExecuteUpdate(s => s.SetProperty(t => t.UpdateDate, touched.Now));
        }

        if (touched.Projects.Count > 0)
        {
            Projects.IgnoreQueryFilters().Where(p => touched.Projects.Contains(p.Id)).ExecuteUpdate(s => s.SetProperty(p => p.UpdateDate, touched.Now));
        }

        Tell(touched);
    }

    private async Task TouchAsync(Touched? touched, CancellationToken ct)
    {
        if (touched is null)
        {
            return;
        }

        if (touched.Tasks.Count > 0)
        {
            await Tasks.IgnoreQueryFilters().Where(t => touched.Tasks.Contains(t.Id)).ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdateDate, touched.Now), ct);
        }

        if (touched.Projects.Count > 0)
        {
            await Projects.IgnoreQueryFilters().Where(p => touched.Projects.Contains(p.Id)).ExecuteUpdateAsync(s => s.SetProperty(p => p.UpdateDate, touched.Now), ct);
        }

        Tell(touched);
    }

    private void Tell(Touched touched)
    {
        if (live is { HasApps: true })
        {
            var projects = touched.ChangedProjects.Concat(touched.Projects).ToHashSet();
            var tasks = touched.Tasks;
            _ = live.AppsChangedAsync(projects, tasks, touched.Owners, current?.AppDeviceTab);
        }
    }

    /// <summary>Fills the audit columns, and turns the delete of a soft record into UpdateState 0. Answers what is below a task or project that changed (see <see cref="Touched"/>).</summary>
    private Touched? Stamp()
    {
        var now = DateTime.UtcNow;
        var user = current?.Id;
        var touched = new Touched(now, [], [], [], []);
        foreach (var entry in ChangeTracker.Entries<Entity>().ToList())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            {
                switch (entry.Entity)
                {
                    case TaskLabel x:
                        touched.Tasks.Add(x.TaskId);
                        break;
                    case TaskComment x:
                        touched.Tasks.Add(x.TaskId);
                        break;
                    case TaskAttachment x:
                        touched.Tasks.Add(x.TaskId);
                        break;
                    case TaskCompletion x:
                        touched.Tasks.Add(x.TaskId);
                        break;
                    case TaskRotation x:
                        touched.Tasks.Add(x.TaskId);
                        break;
                    case Section x:
                        touched.Projects.Add(x.ProjectId);
                        break;
                    case TaskItem x:
                        touched.ChangedProjects.Add(x.ProjectId);
                        if (entry.State == EntityState.Modified && entry.Property(nameof(TaskItem.ProjectId)).OriginalValue is long before)
                        {
                            touched.ChangedProjects.Add(before);
                        }

                        break;
                    case Project x:
                        touched.ChangedProjects.Add(x.Id);
                        break;
                    case Label x:
                        touched.Owners.Add(x.OwnerId);
                        break;
                }
            }
        }

        // a task or project saved in the same go has its new date already (an added one has no id yet: ids of 0 are never touched)
        foreach (var entry in ChangeTracker.Entries<TaskItem>().Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            touched.Tasks.Remove(entry.Entity.Id);
        }

        touched.Tasks.Remove(0);
        foreach (var entry in ChangeTracker.Entries<Project>().Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            touched.Projects.Remove(entry.Entity.Id);
        }

        touched.Projects.Remove(0);

        foreach (var entry in ChangeTracker.Entries<Entity>().ToList())
        {
            var entity = entry.Entity;
            if (entry.State == EntityState.Deleted && entity is SoftEntity soft)
            {
                entry.State = EntityState.Modified;
                soft.UpdateState = SoftEntity.Deleted;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    if (entity.CreateDate == default)
                    {
                        entity.CreateDate = now;
                    }

                    entity.CreateUserId ??= user;
                    entity.UpdateDate = now;
                    entity.UpdateUserId = user ?? entity.CreateUserId;
                    break;
                case EntityState.Modified:
                    entity.UpdateDate = now;
                    entity.UpdateUserId = user ?? entity.UpdateUserId;
                    if (entity is SoftEntity { UpdateState: not SoftEntity.Deleted } updated)
                    {
                        updated.UpdateState = SoftEntity.Updated;
                    }

                    break;
            }
        }

        return touched.Tasks.Count + touched.Projects.Count + touched.ChangedProjects.Count + touched.Owners.Count == 0 ? null : touched;
    }
}

/// <summary>For <c>dotnet ef migrations add</c>: no database is needed to create a migration.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<MatDoDb>
{
    public MatDoDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<MatDoDb>();
        MatDoDb.Use(options, "Host=localhost;Database=matdo;Username=matdo;Password=matdo");
        return new MatDoDb(options.Options);
    }
}
