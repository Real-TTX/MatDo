using MatDo.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatDo.Pages;

/// <summary>What every page behind the sign-in needs: the person, today in their zone, the messages after a redirect.</summary>
public abstract class AppPageModel : PageModel
{
    protected CurrentPerson Me => HttpContext.RequestServices.GetRequiredService<CurrentPerson>();

    protected long UserId => Me.RequiredId;

    public DateOnly Today => Me.Today;

    /// <summary>
    /// A request that names no handler of the page (a POST without <c>?handler=</c>, a handler the page does not have) is not found: Razor Pages would render
    /// the page without running a handler, so without loading what it shows (a 500 on <c>/Teams/Members</c>).
    /// </summary>
    [NonHandler]
    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (context.HandlerMethod is null && context.ActionDescriptor.HandlerMethods.Count > 0)
        {
            context.Result = NotFound();
        }
    }

    protected void Flash(string message) => TempData["Flash"] = message;

    protected void FlashError(string message) => TempData["FlashError"] = message;

    /// <summary>Back to where the person came from, only to an address of this app.</summary>
    protected IActionResult Back(string? returnUrl, string fallback)
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : LocalRedirect(fallback);

    /// <summary>What a new task of the quick add dialog starts with on this page (the project, the day, the label of the page).</summary>
    protected void QuickAddDefaults(QuickAddContext context) => ViewData[QuickAddContext.Key] = context;

    /// <summary>The address of this page with its query, under the host's path base (the return address of the forms on it).</summary>
    public string Here => Request.PathBase + Request.Path + Request.QueryString;
}
