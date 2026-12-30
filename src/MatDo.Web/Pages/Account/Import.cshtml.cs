using MatDo.Localization;
using MatDo.Services.Import;
using Microsoft.AspNetCore.Mvc;

namespace MatDo.Pages.Account;

/// <summary>
/// Import from Todoist: the CSV of a project or a whole backup (ZIP). After the import the page shows what came over and the tasks to look at (<c>?id=</c>, kept with
/// the import, so a reload never imports twice).
/// </summary>
[RequestSizeLimit(RequestLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = RequestLimit)]
public sealed class ImportModel(TodoistImportService imports) : AppPageModel
{
    // above the limit of the file, so a file a little too large gets the message of the page instead of a bare error
    private const long RequestLimit = 2 * TodoistReader.MaxUpload;

    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    public TodoistResult? Result { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (Id is { } id)
        {
            Result = await imports.FindAsync(UserId, id, HttpContext.RequestAborted);
            if (Result is null)
            {
                return NotFound();
            }
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(IFormFile? upload)
    {
        if (upload is null)
        {
            return Refuse(Text.T("Import.FileRequired"));
        }

        TodoistFile file;
        await using (var stream = upload.OpenReadStream())
        {
            file = await TodoistReader.ReadAsync(upload.FileName, stream, Today, Me.Now, HttpContext.RequestAborted);
        }

        if (file.Problem is { } problem)
        {
            return Refuse(Text.T("Import.Problem." + problem));
        }

        // not ended by a browser that goes away: the import comes over as a whole
        var id = await imports.ImportAsync(UserId, file);
        return RedirectToPage("/Account/Import", new { id });
    }

    private IActionResult Refuse(string message)
    {
        Id = null;
        ModelState.AddModelError("upload", message);
        return Page();
    }

    /// <summary>What to look at, in words.</summary>
    public static string Describe(TodoistCheck check) => check.Kind switch
    {
        TodoistCheckKind.Start => Text.T("Import.Check.Start", check.Words ?? string.Empty, check.Date is { } d ? Dates.WithYear(d) : string.Empty),
        TodoistCheckKind.Date => Text.T("Import.Check.Date", check.Words ?? string.Empty),
        TodoistCheckKind.Deadline => Text.T("Import.Check.Deadline", check.Words ?? string.Empty),
        _ => Text.T("Import.Check.Shortened"),
    };

    /// <summary>The numbers of an import ("Tasks: 12 · Sections: 3"), without those that are 0.</summary>
    public static string Numbers(TodoistResult r) => string.Join(" · ", new (string Key, int Count)[]
    {
        ("Import.Count.Tasks", r.Tasks), ("Import.Count.Repeating", r.Repeating), ("Import.Count.Sections", r.Sections),
        ("Import.Count.Labels", r.Labels), ("Import.Count.Comments", r.Comments),
    }.Where(x => x.Count > 0).Select(x => Text.T(x.Key, x.Count)));
}
