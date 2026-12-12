using MatDo.Localization;
using MatDo.Data;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Pages.Labels;

/// <summary>
/// Create, rename and recolour a label; deleting it takes it off every task (the tasks stay). Saving merges per field (<see cref="FieldMerge"/>): a field the
/// person did not change keeps what a device wrote while the page was open.
/// </summary>
public sealed class EditModel(MatDoDb db, TaskService tasks) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long? Id { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string Color { get; set; } = "#808080";

    [BindProperty] public bool IsFavorite { get; set; }

    /// <summary>The values the page showed (JSON, <see cref="FieldMerge"/>).</summary>
    [BindProperty] public string Shown { get; set; } = string.Empty;

    /// <summary>The label's change date when the page was drawn (the base of the merge).</summary>
    [BindProperty] public string ShownStamp { get; set; } = string.Empty;

    public bool IsNew => Id is null;

    public async Task<IActionResult> OnGetAsync()
    {
        if (Id is { } id)
        {
            var label = await db.Labels.FirstOrDefaultAsync(l => l.Id == id && l.OwnerId == UserId);
            if (label is null)
            {
                return NotFound();
            }

            Name = label.Name;
            Color = label.Color;
            IsFavorite = label.IsFavorite;
            Shown = FieldMerge.Write(Fields(label));
            ShownStamp = FieldMerge.Stamp(label.UpdateDate);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Label? label = null;
        if (Id is { } id)
        {
            label = await db.Labels.FirstOrDefaultAsync(l => l.Id == id && l.OwnerId == UserId);
            if (label is null)
            {
                return NotFound();
            }
        }

        // a device changed the label while the page was open: what the person left as it was takes the device's value
        var merged = label is not null && Merge(label);

        // a label is one word in the quick add (@name): spaces become hyphens
        var name = string.Join('-', Name.Trim().TrimStart('@').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0)
        {
            ModelState.AddModelError(nameof(Name), Text.T("Common.NameRequired"));
            return Page();
        }

        var lower = name.ToLower();
        if (await db.Labels.AnyAsync(l => l.OwnerId == UserId && l.Name.ToLower() == lower && l.Id != (Id ?? 0)))
        {
            ModelState.AddModelError(nameof(Name), Text.T("Labels.Taken"));
            return Page();
        }

        if (label is null)
        {
            label = new Label { OwnerId = UserId };
            db.Labels.Add(label);
        }

        label.Name = name.Length > 60 ? name[..60] : name;
        label.Color = Ui.IsColour(Color) ? Color.ToLowerInvariant() : "#808080";
        label.IsFavorite = IsFavorite;
        await db.SaveChangesAsync();
        Flash(IsNew ? Text.T("Common.CreatedNamed", label.Name) : Text.T(merged ? "Common.SavedMerged" : "Common.Saved"));
        return RedirectToPage("/Labels/Index");
    }

    /// <summary>The fields of the label as the page shows them.</summary>
    private static Dictionary<string, string> Fields(Label l) => new()
    {
        [nameof(Name)] = l.Name,
        [nameof(Color)] = l.Color.ToLowerInvariant(),
        [nameof(IsFavorite)] = l.IsFavorite.ToString(),
    };

    /// <summary>The merge per field (<see cref="FieldMerge"/>); true when something of a device was kept.</summary>
    private bool Merge(Label label)
    {
        var mine = new Dictionary<string, string> { [nameof(Name)] = Name, [nameof(Color)] = Color.Trim().ToLowerInvariant(), [nameof(IsFavorite)] = IsFavorite.ToString() };
        var current = Fields(label);
        var theirs = FieldMerge.Theirs(Shown, ShownStamp, label.UpdateDate, mine, current);
        foreach (var key in theirs)
        {
            switch (key)
            {
                case nameof(Name): Name = current[key]; break;
                case nameof(Color): Color = current[key]; break;
                case nameof(IsFavorite): IsFavorite = bool.Parse(current[key]); break;
            }
        }

        return theirs.Count > 0;
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        var label = await db.Labels.FirstOrDefaultAsync(l => l.Id == Id && l.OwnerId == UserId);
        if (label is null)
        {
            return NotFound();
        }

        await tasks.DeleteLabelAsync(label);
        Flash(Text.T("Common.DeletedNamed", label.Name));
        return RedirectToPage("/Labels/Index");
    }
}
