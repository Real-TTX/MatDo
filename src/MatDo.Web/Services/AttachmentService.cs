using MatDo.Data;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using AttachmentProblem = MatDo.Domain.Records.AttachmentProblem;
using AttachmentRules = MatDo.Domain.Records.AttachmentRules;

namespace MatDo.Services;

/// <summary>A file sent to be attached: its name as the sender gave it, the length it says, and the bytes.</summary>
public sealed record AttachmentUpload(string Name, Stream Content);

/// <summary>What became of an upload: the attachment, or why not (<see cref="Problem"/>), or neither when the task is not the person's to see.</summary>
public sealed record AttachmentAdded(TaskAttachment? Attachment, AttachmentProblem? Problem)
{
    public bool NotFound => Attachment is null && Problem is null;
}

/// <summary>What became of a removal.</summary>
public enum AttachmentRemoval
{
    Removed,
    NotFound,

    /// <summary>The person sees it but someone else added it (only one's own can be removed, as comments).</summary>
    NotYours,
}

/// <summary>
/// The attachments of tasks (ThixDo docs/ATTACHMENTS.md): list, add, read, remove – for the pages, the browser API and the API for apps. The bytes are kept
/// in the database (<see cref="TaskAttachmentContent"/>); the limits are the domain's (<see cref="AttachmentRules"/>: 25 MB a file, 50 a task, 1 GB a person,
/// no programs). Every query starts with the tasks the person sees.
/// </summary>
public sealed class AttachmentService(MatDoDb db, TaskService tasks)
{
    private static readonly FileExtensionContentTypeProvider Types = new();

    /// <summary>Types a browser could run as a page of MatDo: they are always served as bytes.</summary>
    private static readonly HashSet<string> ActiveTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text/html", "application/xhtml+xml", "image/svg+xml", "text/xml", "application/xml", "text/javascript", "application/javascript", "application/x-javascript",
    };

    /// <summary>The attachments of a task the person sees, oldest first (with their authors).</summary>
    public async Task<List<TaskAttachment>> ListAsync(long userId, long taskId, CancellationToken ct = default)
    {
        var visible = tasks.Visible(userId);
        return await db.Attachments.AsNoTracking().Include(a => a.Author)
            .Where(a => a.TaskId == taskId && visible.Any(t => t.Id == taskId))
            .OrderBy(a => a.CreateDate).ThenBy(a => a.Id).ToListAsync(ct);
    }

    /// <summary>Attaches a file to a task the person sees: the limits first, then the bytes (never more than the limit read, whatever length the sender said).</summary>
    public async Task<AttachmentAdded> AddAsync(long userId, long taskId, AttachmentUpload upload, CancellationToken ct = default)
    {
        if (!await tasks.Visible(userId).AnyAsync(t => t.Id == taskId, ct))
        {
            return new AttachmentAdded(null, null);
        }

        var name = CleanName(upload.Name);
        var count = await db.Attachments.CountAsync(a => a.TaskId == taskId, ct);
        if (AttachmentRules.Check(name, 0, count) is { } early)
        {
            return new AttachmentAdded(null, early);
        }

        var bytes = await ReadAsync(upload.Content, ct);
        if (bytes is null)
        {
            return new AttachmentAdded(null, AttachmentProblem.TooLarge);
        }

        if (bytes.Length == 0)
        {
            return new AttachmentAdded(null, AttachmentProblem.Empty);
        }

        var used = await db.Attachments.Where(a => a.AuthorId == userId).SumAsync(a => (long?)a.Size, ct) ?? 0;
        if (used + bytes.LongLength > AttachmentRules.MaxBytesPerPerson)
        {
            return new AttachmentAdded(null, AttachmentProblem.Quota);
        }

        var attachment = new TaskAttachment
        {
            TaskId = taskId,
            AuthorId = userId,
            Name = name,
            ContentType = TypeOf(name),
            Size = bytes.LongLength,
            Content = new TaskAttachmentContent { Bytes = bytes },
        };
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(ct);
        attachment.Content = null;
        return new AttachmentAdded(attachment, null);
    }

    /// <summary>An attachment of a task the person sees with its bytes; null when there is none for them.</summary>
    public async Task<TaskAttachment?> OpenAsync(long userId, long attachmentId, CancellationToken ct = default)
    {
        var visible = tasks.Visible(userId);
        return await db.Attachments.AsNoTracking().Include(a => a.Content)
            .FirstOrDefaultAsync(a => a.Id == attachmentId && visible.Any(t => t.Id == a.TaskId), ct);
    }

    /// <summary>The task an attachment the person sees hangs on (for the answers that carry the task); null when there is none for them.</summary>
    public async Task<long?> TaskOfAsync(long userId, long attachmentId, CancellationToken ct = default)
    {
        var visible = tasks.Visible(userId);
        return await db.Attachments.Where(a => a.Id == attachmentId && visible.Any(t => t.Id == a.TaskId)).Select(a => (long?)a.TaskId).FirstOrDefaultAsync(ct);
    }

    /// <summary>Removes an attachment the person added to a task they see (softly; its bytes go at once).</summary>
    public async Task<AttachmentRemoval> RemoveAsync(long userId, long attachmentId, CancellationToken ct = default)
    {
        var visible = tasks.Visible(userId);
        var attachment = await db.Attachments.FirstOrDefaultAsync(a => a.Id == attachmentId && visible.Any(t => t.Id == a.TaskId), ct);
        if (attachment is null)
        {
            return AttachmentRemoval.NotFound;
        }

        if (attachment.AuthorId != userId)
        {
            return AttachmentRemoval.NotYours;
        }

        db.Attachments.Remove(attachment);
        await db.SaveChangesAsync(ct);
        await db.AttachmentContents.Where(c => c.Id == attachmentId).ExecuteDeleteAsync(ct);
        return AttachmentRemoval.Removed;
    }

    /// <summary>How much the person keeps in attachments (for the limit).</summary>
    public async Task<long> UsedAsync(long userId, CancellationToken ct = default)
        => await db.Attachments.Where(a => a.AuthorId == userId).SumAsync(a => (long?)a.Size, ct) ?? 0;

    /// <summary>The type an attachment is served as: by its extension, the active ones (a page, SVG, a script) as plain bytes.</summary>
    public static string ServedType(TaskAttachment attachment) => ActiveTypes.Contains(attachment.ContentType) ? "application/octet-stream" : attachment.ContentType;

    /// <summary>Why a file was not attached, in the person's language (<paramref name="used"/>: what their attachments take up, for the quota).</summary>
    public static string Message(AttachmentProblem problem, long used = 0) => problem switch
    {
        AttachmentProblem.Program => Localization.Text.T("Attachments.Program"),
        AttachmentProblem.TooLarge => Localization.Text.T("Attachments.TooLarge", Size(AttachmentRules.MaxBytes)),
        AttachmentProblem.TooMany => Localization.Text.T("Attachments.TooMany", AttachmentRules.MaxPerTask),
        AttachmentProblem.Empty => Localization.Text.T("Attachments.Empty"),
        AttachmentProblem.Quota => Localization.Text.T("Attachments.Quota", Size(used)),
        _ => Localization.Text.T("Attachments.NoName"),
    };

    /// <summary>A size in words: 820 B, 184 KB, 1,3 MB / 1.3 MB, 25 MB (in the language of the page: its UI culture).</summary>
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var format = unit == 0 || value >= 10 || value % 1 == 0 ? "0" : "0.0";
        return $"{value.ToString(format, System.Globalization.CultureInfo.CurrentUICulture)} {units[unit]}";
    }

    /// <summary>A name as a file of every system takes it: no folder, no control or reserved character, at most <see cref="AttachmentRules.MaxNameLength"/> with the extension kept.</summary>
    public static string CleanName(string? name)
    {
        var bare = (name ?? string.Empty).Replace('\\', '/');
        bare = bare[(bare.LastIndexOf('/') + 1)..];
        var cleaned = new string(bare.Select(c => char.IsControl(c) || "<>:\"|?*".Contains(c) ? ' ' : c).ToArray()).Trim().Trim('.').Trim();
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length > AttachmentRules.MaxNameLength)
        {
            var extension = Path.GetExtension(cleaned);
            extension = extension.Length <= 16 ? extension : string.Empty;
            cleaned = cleaned[..(AttachmentRules.MaxNameLength - extension.Length)].TrimEnd() + extension;
        }

        return cleaned;
    }

    private static string TypeOf(string name) => Types.TryGetContentType(name, out var type) ? type : "application/octet-stream";

    /// <summary>The bytes of an upload, or null when there are more than <see cref="AttachmentRules.MaxBytes"/>.</summary>
    private static async Task<byte[]?> ReadAsync(Stream content, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > AttachmentRules.MaxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
