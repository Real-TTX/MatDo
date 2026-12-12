using MatDo.Localization;
using MatDo.Data;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Pages.Sections;

/// <summary>
/// Rename, move and delete a section. Its name is unique in the project; its place among the sections of the project moves up and down one step at a time.
/// Deleting it keeps its tasks: they move to the part of the project without a section.
/// </summary>
public sealed class EditModel(MatDoDb db, ProjectService projects) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long Id { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    public Project Project { get; private set; } = null!;

    /// <summary>The sections of the project in their order (this one among them).</summary>
    public List<Section> Siblings { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is not { } section)
        {
            return NotFound();
        }

        Name = section.Name;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await LoadAsync() is not { } section)
        {
            return NotFound();
        }

        var name = Name.Trim().Length > 120 ? Name.Trim()[..120] : Name.Trim();
        if (name.Length == 0)
        {
            ModelState.AddModelError(nameof(Name), Text.T("Common.NameRequired"));
        }
        else if (!string.Equals(name, section.Name, StringComparison.CurrentCultureIgnoreCase) && await projects.SectionNameTakenAsync(section.ProjectId, name, section.Id))
        {
            ModelState.AddModelError(nameof(Name), Text.T("Sections.Taken", name));
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        section.Name = name;
        await db.SaveChangesAsync();
        Flash(Text.T("Common.Saved"));
        return RedirectToPage("/Projects/View", new { id = section.ProjectId });
    }

    /// <summary>One place up (<paramref name="by"/> -1) or down (+1) among the sections of the project; the page stays for the next step.</summary>
    public async Task<IActionResult> OnPostMoveAsync(int by)
    {
        if (await LoadAsync() is not { } section)
        {
            return NotFound();
        }

        if (await projects.MoveSectionAsync(section, by))
        {
            Flash(Text.T("Sections.Moved"));
        }

        return RedirectToPage("/Sections/Edit", null, new { id = section.Id }, "order");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await LoadAsync() is not { } section)
        {
            return NotFound();
        }

        await projects.DeleteSectionAsync(section);
        Flash(Text.T("Sections.Deleted", section.Name));
        return RedirectToPage("/Projects/View", new { id = section.ProjectId });
    }

    private async Task<Section?> LoadAsync()
    {
        var ids = projects.VisibleIds(UserId);
        var section = await db.Sections.Include(s => s.Project).FirstOrDefaultAsync(s => s.Id == Id && ids.Contains(s.ProjectId));
        if (section is not null)
        {
            Project = section.Project!;
            Siblings = await db.Sections.Where(s => s.ProjectId == section.ProjectId).OrderBy(s => s.SortOrder).ThenBy(s => s.Id).AsNoTracking().ToListAsync();
            ViewData["ActiveProject"] = section.ProjectId;
        }

        return section;
    }
}
