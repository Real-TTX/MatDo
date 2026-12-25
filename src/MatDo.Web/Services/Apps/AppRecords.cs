namespace MatDo.Services.Apps;

// The records of the API for apps in ThixDo's format (ThixDo docs/FORMAT.md): camelCase, ids as strings of MatDo's numbers, dates yyyy-MM-dd, times HH:mm,
// moments ISO 8601 with offset (UTC), revision = the ticks of UpdateDate. Every record is written with all its properties (null included).

public sealed record ApiSection(string Id, string Name, int SortOrder);

public sealed record ApiProject(
    string Id,
    long Revision,
    DateTimeOffset UpdatedAt,
    string? UpdatedBy,
    string Name,
    string Color,
    string? ParentId,
    bool IsInbox,
    bool IsFavorite,
    bool IsArchived,
    int SortOrder,
    IReadOnlyList<ApiSection> Sections,
    string? TeamId,
    string? TeamName,
    string View);

public sealed record ApiLabel(string Id, long Revision, DateTimeOffset UpdatedAt, string? UpdatedBy, string Name, string Color, bool IsFavorite, int SortOrder);

public sealed record ApiComment(string Id, string Author, string Text, DateTimeOffset CreatedAt, string AuthorId);

/// <summary>An attachment of a task (ThixDo docs/ATTACHMENTS.md): its bytes at <c>attachments/{id}</c>.</summary>
public sealed record ApiAttachment(string Id, string Name, long Size, string ContentType, DateTimeOffset CreatedAt, string CreatedBy, string CreatedById);

public sealed record ApiCompletion(string Id, DateTimeOffset At, string? By, string? DueDate, string? NextDue);

public sealed record ApiTask(
    string Id,
    long Revision,
    DateTimeOffset UpdatedAt,
    string? UpdatedBy,
    DateTimeOffset CreatedAt,
    string ProjectId,
    string? SectionId,
    string? ParentId,
    string Content,
    string? Description,
    int Priority,
    string? DueDate,
    string? DueTime,
    int? DurationMinutes,
    string? PlannedAt,
    string? Recurrence,
    string? RecurrenceText,
    string? DeadlineDate,
    IReadOnlyList<string> Labels,
    bool IsCompleted,
    DateTimeOffset? CompletedAt,
    int SortOrder,
    string? AssigneeId,
    string? AssigneeName,
    string Source,
    IReadOnlyList<ApiComment> Comments,
    IReadOnlyList<ApiCompletion> Completions,
    IReadOnlyList<string> Rotation,
    IReadOnlyList<ApiAttachment> Attachments);

/// <summary>The words of the keywords of the person (<c>KeywordKind</c>, camelCase) – the Settings record of the format.</summary>
public sealed record ApiSettings(string Id, long Revision, DateTimeOffset? UpdatedAt, IReadOnlyDictionary<string, IReadOnlyList<string>> Keywords);

public sealed record ApiDeleted(string Kind, string Id);

/// <summary>The answer of <c>GET changes</c>.</summary>
public sealed record ApiChanges(
    bool Full,
    IReadOnlyList<ApiProject> Projects,
    IReadOnlyList<ApiLabel> Labels,
    IReadOnlyList<ApiTask> Tasks,
    ApiSettings Settings,
    IReadOnlyList<ApiDeleted> Deleted,
    string Cursor);

/// <summary>The answer of <c>GET me</c>.</summary>
public sealed record ApiMe(
    string Id,
    string Name,
    string Email,
    string TimeZone,
    string Language,
    string Today,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Keywords,
    IReadOnlyList<string> Features,
    ApiLimits Limits);

/// <summary>The limits of the server a client checks before it sends (<c>GET me</c>): the largest attachment, how many a task carries, how much a person keeps.</summary>
public sealed record ApiLimits(long AttachmentBytes, int AttachmentsPerTask, long AttachmentBytesPerPerson);

public sealed record ApiMember(string Id, string Name);

public sealed record ApiMark(int Start, int Length, string Kind);

/// <summary>The answer of <c>POST parse</c>: what the quick add reads, and the marks for the live highlighting.</summary>
public sealed record ApiParse(
    string Content,
    string? DueDate,
    string? DueTime,
    int? DurationMinutes,
    string? Recurrence,
    string? RecurrenceText,
    int? Priority,
    string? ProjectId,
    string? ProjectName,
    string? SectionId,
    string? SectionName,
    IReadOnlyList<string> Labels,
    string? DeadlineDate,
    string? Description,
    IReadOnlyList<ApiMark> Marks);

/// <summary>A failed change of the API for apps: the code (<c>invalid</c>, <c>not_found</c>, <c>forbidden</c>, <c>inbox</c> …), the field it is about and the HTTP status.</summary>
public sealed record ApiFailure(int Status, string Error, string Message, string? Field = null)
{
    public static ApiFailure NotFound() => new(StatusCodes.Status404NotFound, "not_found", Localization.Text.T("Api.Apps.NotFound"));

    public static ApiFailure Invalid(string field, string message) => new(StatusCodes.Status422UnprocessableEntity, "invalid", message, field);

    public static ApiFailure Forbidden() => new(StatusCodes.Status403Forbidden, "forbidden", Localization.Text.T("Api.Apps.Forbidden"));

    public static ApiFailure Inbox() => new(StatusCodes.Status409Conflict, "inbox", Localization.Text.T("Api.Apps.Inbox"));
}

/// <summary>The id of a record in the API: MatDo's number as a string.</summary>
public static class ApiId
{
    public static string Of(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string? Of(long? id) => id is { } v ? Of(v) : null;

    public static bool TryParse(string? text, out long id) => long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out id) && id > 0;

    public static DateTimeOffset Moment(DateTime utc) => new(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    public static DateTimeOffset? Moment(DateTime? utc) => utc is { } d ? Moment(d) : null;
}

/// <summary>A team of the person (<c>GET teams</c>): their role (<c>owner</c> or <c>member</c>), how many members and projects it has.</summary>
public sealed record ApiTeam(string Id, string Name, string? Description, string Color, string Role, int Members, int Projects);

/// <summary>A member of a team: <c>id</c> is the membership (for the role and removing), <c>userId</c> the person (the assignee, the rotation).</summary>
public sealed record ApiTeamMember(string Id, string UserId, string Name, string Email, string Role, bool IsMe);

/// <summary>One slot of the cleaning plan: the task, its date in the week, whose turn it is, whether it is the one due now (<c>isNext</c>) or was done (by whom).</summary>
public sealed record ApiPlanEntry(string TaskId, string Content, string ProjectId, string ProjectName, string Date, string? AssigneeId, string? AssigneeName, bool IsNext, bool Done, string? DoneBy);

/// <summary>The answer of <c>GET teams/{id}/plan</c>: a week (Monday to Sunday) of the repeating team tasks that rotate, person by person.</summary>
public sealed record ApiPlan(string TeamId, string TeamName, string WeekStart, string WeekEnd, bool AnyPlan, IReadOnlyList<ApiTeamMember> Members, IReadOnlyList<ApiPlanEntry> Entries);
