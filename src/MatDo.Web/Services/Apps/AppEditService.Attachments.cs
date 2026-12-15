using MatDo.Localization;
using AttachmentProblem = MatDo.Domain.Records.AttachmentProblem;

namespace MatDo.Services.Apps;

/// <summary>The attachments of the API for apps (<c>tasks/{id}/attachments</c>, <c>attachments/{id}</c>; ThixDo docs/ATTACHMENTS.md › MatDo server).</summary>
public sealed partial class AppEditService
{
    /// <summary>
    /// Attaches the bytes of a request to a task: 404 for a task the person does not see, 413 <c>too_large</c>, 507 <c>quota</c>, 422 for a program, an empty
    /// file, a name missing or a task that carries the most already (field <c>name</c>, <c>body</c> or <c>attachments</c>).
    /// </summary>
    public async Task<ApiFailure?> AddAttachmentAsync(AttachmentService files, long userId, long taskId, string? name, Stream content, CancellationToken ct = default)
    {
        var added = await files.AddAsync(userId, taskId, new AttachmentUpload(name ?? string.Empty, content), ct);
        if (added.NotFound)
        {
            return ApiFailure.NotFound();
        }

        if (added.Problem is { } problem)
        {
            return await FailureOfAsync(files, userId, problem, ct);
        }

        await TellTaskAsync(taskId);
        return null;
    }

    /// <summary>Removes an attachment the person added (403 when someone else added it, 404 when the person does not see it); the task it hung on.</summary>
    public async Task<(ApiFailure? Failure, long TaskId)> RemoveAttachmentAsync(AttachmentService files, long userId, long attachmentId, CancellationToken ct = default)
    {
        if (await files.TaskOfAsync(userId, attachmentId, ct) is not { } taskId)
        {
            return (ApiFailure.NotFound(), 0);
        }

        switch (await files.RemoveAsync(userId, attachmentId, ct))
        {
            case AttachmentRemoval.NotYours:
                return (new ApiFailure(StatusCodes.Status403Forbidden, "forbidden", Text.T("Attachments.NotYours")), taskId);
            case AttachmentRemoval.NotFound:
                return (ApiFailure.NotFound(), taskId);
            default:
                await TellTaskAsync(taskId);
                return (null, taskId);
        }
    }

    /// <summary>The answer of a file that was not attached.</summary>
    public static async Task<ApiFailure> FailureOfAsync(AttachmentService files, long userId, AttachmentProblem problem, CancellationToken ct = default) => problem switch
    {
        AttachmentProblem.TooLarge => new ApiFailure(StatusCodes.Status413RequestEntityTooLarge, "too_large", AttachmentService.Message(problem)),
        AttachmentProblem.Quota => new ApiFailure(StatusCodes.Status507InsufficientStorage, "quota", AttachmentService.Message(problem, await files.UsedAsync(userId, ct))),
        AttachmentProblem.Empty => ApiFailure.Invalid("body", AttachmentService.Message(problem)),
        AttachmentProblem.TooMany => ApiFailure.Invalid("attachments", AttachmentService.Message(problem)),
        _ => ApiFailure.Invalid("name", AttachmentService.Message(problem)),
    };
}
