namespace MatDo.Data;

/// <summary>What every record has: an Id (BIGINT) and who created and changed it, and when (the columns are filled by <see cref="MatDoDb"/>).</summary>
public abstract class Entity
{
    public long Id { get; set; }

    public DateTime CreateDate { get; set; }

    public long? CreateUserId { get; set; }

    public DateTime UpdateDate { get; set; }

    public long? UpdateUserId { get; set; }
}

/// <summary>A record that supports soft delete: 0 = deleted, 1 = created, 2 = updated. A deleted record is hidden by a query filter.</summary>
public abstract class SoftEntity : Entity
{
    public const short Deleted = 0;
    public const short Created = 1;
    public const short Updated = 2;

    public short UpdateState { get; set; } = Created;
}

public enum TeamRole
{
    Owner = 1,
    Member = 2,
}

/// <summary>Where a task came from.</summary>
public enum TaskSource
{
    App = 0,
    Webhook = 1,

    /// <summary>Noted without a network and sent when it came back (offline.js).</summary>
    Offline = 2,

    /// <summary>Made by a phone app through the API for apps (MatDo for iPhone); the desktop app is <see cref="App"/>.</summary>
    Mobile = 3,
}

/// <summary>A browser or an installed app that receives notifications (Web Push): the subscription the browser handed out. Deleted when the push service says it is gone.</summary>
public sealed class PushDevice : Entity
{
    public long UserId { get; set; }

    /// <summary>The address of the push service for this browser; unique.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>The public key (P-256) and the secret of the browser, both base64url: the message is encrypted for them.</summary>
    public string P256dh { get; set; } = string.Empty;

    public string Auth { get; set; } = string.Empty;

    /// <summary>What the device is, for the list in the settings ("iPhone · Safari").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The language of the browser when it subscribed (for a person whose language is "automatic").</summary>
    public string Language { get; set; } = string.Empty;

    public DateTime? LastSentDate { get; set; }
}

/// <summary>A word of the quick add that introduces a value: <c>Projekt</c> in "Projekt EIMER".</summary>
public sealed class UserKeyword : SoftEntity
{
    public long UserId { get; set; }

    public KeywordKind Kind { get; set; }

    public string Word { get; set; } = string.Empty;
}

/// <summary>A group of people that share projects.</summary>
public sealed class Team : SoftEntity
{
    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string Color { get; set; } = "#d03d33";

    public List<TeamMember> Members { get; set; } = [];
}

public sealed class TeamMember : Entity
{
    public long TeamId { get; set; }

    public Team? Team { get; set; }

    public long UserId { get; set; }

    public Person? User { get; set; }

    public TeamRole Role { get; set; } = TeamRole.Member;
}

/// <summary>A list of tasks. Personal (<see cref="TeamId"/> is null: only the owner sees it) or of a team (every member sees and changes it).</summary>
public sealed class Project : SoftEntity
{
    public long OwnerId { get; set; }

    public Person? Owner { get; set; }

    public long? TeamId { get; set; }

    public Team? Team { get; set; }

    public long? ParentId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Color { get; set; } = "#808080";

    /// <summary>The inbox of its owner: every person has exactly one, it cannot be deleted or renamed.</summary>
    public bool IsInbox { get; set; }

    public bool IsFavorite { get; set; }

    public bool IsArchived { get; set; }

    public int SortOrder { get; set; }

    /// <summary>How the project is shown: <see cref="ProjectViews.List"/> (the default), <see cref="ProjectViews.Board"/> or <see cref="ProjectViews.Calendar"/> –
    /// a property of the project, as in Todoist: every device and every member of its team sees the same view (ThixDo docs/FORMAT.md, field <c>view</c>).</summary>
    public string View { get; set; } = ProjectViews.List;
}

/// <summary>The views of a project (<c>Project.View</c>, the field <c>view</c> of ThixDo's format).</summary>
public static class ProjectViews
{
    public const string List = "list";

    public const string Board = "board";

    public const string Calendar = "calendar";

    public static readonly IReadOnlyList<string> All = [List, Board, Calendar];

    /// <summary>The view a stored or sent value means: one of <see cref="All"/>; anything else (a newer client's view) is shown as the list.</summary>
    public static string Of(string? value) => value is Board or Calendar ? value : List;

    public static bool IsKnown(string? value) => value is List or Board or Calendar;
}

public sealed class Section : SoftEntity
{
    public long ProjectId { get; set; }

    public Project? Project { get; set; }

    public string Name { get; set; } = string.Empty;

    public int SortOrder { get; set; }
}

/// <summary>
/// A task. The due date is a date of the calendar (and an optional time of day) in the time zone of the person, like Todoist's "floating" dates:
/// "tomorrow at 9" stays 9 o'clock wherever the person is.
/// </summary>
public sealed class TaskItem : SoftEntity
{
    public long ProjectId { get; set; }

    public Project? Project { get; set; }

    public long? SectionId { get; set; }

    public Section? Section { get; set; }

    /// <summary>The task this one is a sub-task of.</summary>
    public long? ParentId { get; set; }

    public TaskItem? Parent { get; set; }

    public string Content { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>1 (highest, red) to 4 (none), as in Todoist's p1 .. p4.</summary>
    public int Priority { get; set; } = 4;

    public DateOnly? DueDate { get; set; }

    public TimeOnly? DueTime { get; set; }

    /// <summary>How long the task takes, in minutes (1 to 1440); null: not said.</summary>
    public int? DurationMinutes { get; set; }

    /// <summary>
    /// A repeating task moved in the timeline of its day: the day and time of this one occurrence (floating, as <see cref="DueDate"/>). It counts while its day is
    /// the due date (<see cref="MatDo.Domain.Records.TaskRules.TimeOf"/>), so a check-off ends it. Read <see cref="Time"/>.
    /// </summary>
    public DateTime? PlannedAt { get; set; }

    /// <summary>The time of the task on its date: its own, or the one this occurrence was moved to.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public TimeOnly? Time => MatDo.Domain.Records.TaskRules.TimeOf(Recurrence, DueDate, DueTime, PlannedAt);

    /// <summary>The rule of a repeating task (<see cref="MatDo.Domain.Parsing.Recurrence"/>), and the words it was given in.</summary>
    public string? Recurrence { get; set; }

    public string? RecurrenceText { get; set; }

    public DateOnly? DeadlineDate { get; set; }

    public bool IsCompleted { get; set; }

    public DateTime? CompletedDate { get; set; }

    public long? AssigneeId { get; set; }

    public Person? Assignee { get; set; }

    public int SortOrder { get; set; }

    public TaskSource Source { get; set; } = TaskSource.App;

    /// <summary>The moment (UTC) of the due date and time the reminder was sent for; a new date or time is a new moment and so a new reminder.</summary>
    public DateTime? RemindedFor { get; set; }

    /// <summary>The id an app gave the task when it made it (<c>POST /api/apps/v1/tasks</c>): the same person and id again give the same task (an offline queue that retries).</summary>
    public Guid? ClientId { get; set; }

    public List<TaskLabel> Labels { get; set; } = [];

    /// <summary>The people a repeating task hands over to in turn (the "Putzplan"): each new instance moves to the next, in <see cref="TaskRotation.SortOrder"/>.</summary>
    public List<TaskRotation> Rotations { get; set; } = [];
}

public sealed class Label : SoftEntity
{
    public long OwnerId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Color { get; set; } = "#808080";

    public bool IsFavorite { get; set; }

    public int SortOrder { get; set; }
}

public sealed class TaskLabel : Entity
{
    public long TaskId { get; set; }

    public TaskItem? Task { get; set; }

    public long LabelId { get; set; }

    public Label? Label { get; set; }
}

/// <summary>
/// One check-off of a task: who did it, when, for which date, and whose turn it was. A repeating task stays one task and moves on, so this is the only trace of
/// each time it was done; <see cref="NextDue"/> is where it moved to, so that the newest check-off can be undone while the task is still there.
/// </summary>
public sealed class TaskCompletion : Entity
{
    public long TaskId { get; set; }

    public TaskItem? Task { get; set; }

    /// <summary>Who checked it off (null when that account is gone).</summary>
    public long? UserId { get; set; }

    public Person? User { get; set; }

    /// <summary>Whose turn it was (the assignee at that moment).</summary>
    public long? AssigneeId { get; set; }

    public Person? Assignee { get; set; }

    /// <summary>The moment (UTC).</summary>
    public DateTime CompletedAt { get; set; }

    /// <summary>The date that was done (the due date at that moment).</summary>
    public DateOnly? DueDate { get; set; }

    /// <summary>For a repeating task: the date it moved to. Null for a task that was completed for good.</summary>
    public DateOnly? NextDue { get; set; }
}

/// <summary>One person in the rotation of a repeating task (the "Putzplan"). The order (<see cref="SortOrder"/>) decides whose turn comes next.</summary>
public sealed class TaskRotation : Entity
{
    public long TaskId { get; set; }

    public TaskItem? Task { get; set; }

    public long UserId { get; set; }

    public Person? User { get; set; }

    public int SortOrder { get; set; }
}

public sealed class TaskComment : SoftEntity
{
    /// <summary>The longest comment: the pages, the API for apps and the move of old lists cut there.</summary>
    public const int MaxLength = 10000;

    public long TaskId { get; set; }

    public long AuthorId { get; set; }

    public Person? Author { get; set; }

    public string Text { get; set; } = string.Empty;
}

/// <summary>
/// A file hung on a task (ThixDo docs/ATTACHMENTS.md): name, type, size and who added it; the bytes are in <see cref="TaskAttachmentContent"/> (in the database,
/// so both hosts keep them without a volume of their own and a backup of the database has them). Removed softly; its bytes go at once.
/// </summary>
public sealed class TaskAttachment : SoftEntity
{
    public long TaskId { get; set; }

    public long AuthorId { get; set; }

    public Person? Author { get; set; }

    public string Name { get; set; } = string.Empty;

    public string ContentType { get; set; } = "application/octet-stream";

    public long Size { get; set; }

    /// <summary>The bytes (loaded only when asked for).</summary>
    public TaskAttachmentContent? Content { get; set; }
}

/// <summary>The bytes of an attachment, apart so a list of attachments never loads them. Its id is the attachment's.</summary>
public sealed class TaskAttachmentContent
{
    public long Id { get; set; }

    public byte[] Bytes { get; set; } = [];
}

/// <summary>An address that creates tasks (Apple Shortcuts, Zapier, curl): <c>POST /api/v1/webhook/{Token}</c>. The token is the secret.</summary>
public sealed class WebhookToken : SoftEntity
{
    public long UserId { get; set; }

    public string Name { get; set; } = string.Empty;

    public Guid Token { get; set; } = Guid.NewGuid();

    /// <summary>Where a task goes when its text names no project; null = the inbox.</summary>
    public long? ProjectId { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime? LastUsedDate { get; set; }

    public int UseCount { get; set; }
}


/// <summary>
/// A person of MatDo: one row per person of the host, <see cref="Entity.Id"/> = the host's account id (not generated here). Every table that points to a person
/// points to this one. The host owns the account (sign-in, password, role, sessions, devices); MatDo keeps beside it what the product needs: the name and the address
/// (copied from the host, for the lists and the team), the zone and the language, the automatic projects and labels, the reminders and the daily overview.
/// The standalone MatDo keeps it with its accounts (same ids), MatCloud's adapter makes it at the first visit of an account (MatDesign docs/PRODUCT-MODULES.md section 2).
/// </summary>
public sealed class Person : Entity
{
    /// <summary>The name shown in lists, comments, teams and the Putzplan (copied from the host).</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The address of the account (copied from the host, lower case); the team finds people by the host's answer, never by this column.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>The IANA time zone "today" and every due date are computed in.</summary>
    public string TimeZone { get; set; } = "Europe/Berlin";

    /// <summary>The language of the interface: en or de; empty = the language of the browser.</summary>
    public string Language { get; set; } = string.Empty;

    /// <summary>A project named by the quick add or the webhook that does not exist is created instead of being ignored.</summary>
    public bool AutoCreateProjects { get; set; }

    /// <summary>A label named by the quick add that does not exist is created (the default, like Todoist).</summary>
    public bool AutoCreateLabels { get; set; } = true;

    /// <summary>Minutes before the time of a task its reminder is sent (0 = at the time); null = no reminders.</summary>
    public int? ReminderMinutes { get; set; } = 0;

    /// <summary>The time of the daily overview (the tasks of today and the overdue ones); null = none.</summary>
    public TimeOnly? DigestTime { get; set; } = new(8, 0);

    /// <summary>The day the last overview was sent (in the zone of the person), so it goes once a day.</summary>
    public DateOnly? LastDigestDate { get; set; }
}

/// <summary>The settings of MatDo in one installation of a host (one row, Id 1): each host has its own.</summary>
public sealed class DoSetting : Entity
{
    /// <summary>The key pair (P-256, base64url) the app signs its notifications with (VAPID); made at the first need, kept for good: a new pair ends every subscription.</summary>
    public string? VapidPublicKey { get; set; }

    public string? VapidPrivateKey { get; set; }
}

/// <summary>
/// A list that was moved into MatDo from another store, once per person and source (MatDesign docs/PRODUCT-MODULES.md section 5): when, and what came over
/// (<see cref="Counts"/>, JSON). Its row makes the import run once; a failed one leaves none and is tried again.
/// </summary>
public sealed class ListImport : Entity
{
    public long PersonId { get; set; }

    /// <summary>Where the list came from (named by the host: <c>cloud</c> for the items of the general sync).</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>What was moved, skipped and could not be kept (JSON of <see cref="Services.Import.ImportCounts"/>).</summary>
    public string Counts { get; set; } = "{}";
}

/// <summary>The kinds of records whose keys of another store MatDo remembers (<see cref="LegacyId"/>).</summary>
public enum LegacyKind
{
    Project = 0,
    Section = 1,
    Label = 2,
    Task = 3,
}

/// <summary>
/// The key a moved record had in the store it came from, and its id in MatDo: a device renames its local copy once (<c>GET legacy-ids</c> of the API for apps)
/// and replays what it had not sent yet without duplicates; the host's old addresses are redirected by it. Kept for 90 days (<see cref="Services.Import.ListImportService.ForgetAsync"/>).
/// </summary>
public sealed class LegacyId : Entity
{
    public long PersonId { get; set; }

    public string Source { get; set; } = string.Empty;

    public LegacyKind Kind { get; set; }

    public string OldKey { get; set; } = string.Empty;

    public long NewId { get; set; }
}
