using MatDo.Data;
using MatDo.Hosting;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services;

/// <summary>
/// The people of MatDo: a <see cref="Person"/> per account of the host, with the same id. The host calls <see cref="EnsureAsync"/> when an account comes (the standalone
/// MatDo at the registration and at every sign-in, MatCloud's adapter at the first visit of an account); a person a team adds is made the same way.
/// </summary>
public sealed class PeopleService(MatDoDb db)
{
    /// <summary>The keywords a new person starts with; the person changes them in the settings.</summary>
    public static readonly IReadOnlyList<(KeywordKind Kind, string Word)> DefaultKeywords =
    [
        (KeywordKind.Project, "Projekt"),
        (KeywordKind.Project, "Project"),
        (KeywordKind.Label, "Label"),
        (KeywordKind.Label, "Etikett"),
        (KeywordKind.Priority, "Priorität"),
        (KeywordKind.Priority, "Priority"),
        (KeywordKind.Section, "Abschnitt"),
        (KeywordKind.Deadline, "Deadline"),
        (KeywordKind.Deadline, "Frist"),
        (KeywordKind.Description, "Beschreibung"),
        (KeywordKind.Description, "Notiz"),
    ];

    /// <summary>
    /// The person of an account of the host: made at the first time (with <paramref name="timeZone"/> and <paramref name="language"/>, the inbox and the default keywords),
    /// else its name and address follow the host's. Answers the person.
    /// </summary>
    public async Task<Person> EnsureAsync(DoPerson account, string? timeZone = null, string? language = null, CancellationToken ct = default)
    {
        var person = await db.People.FirstOrDefaultAsync(p => p.Id == account.Id, ct);
        if (person is null)
        {
            person = new Person
            {
                Id = account.Id,
                DisplayName = account.DisplayName,
                Email = account.Email,
                TimeZone = string.IsNullOrWhiteSpace(timeZone) ? "Europe/Berlin" : timeZone,
                Language = language ?? string.Empty,
                CreateUserId = account.Id,
            };
            db.People.Add(person);
        }
        else
        {
            person.DisplayName = account.DisplayName;
            person.Email = account.Email;
        }

        await db.SaveChangesAsync(ct);
        await ProvisionAsync(account.Id, ct);
        return person;
    }

    /// <summary>The inbox and the keywords of a new person (a person who has them keeps them).</summary>
    public async Task ProvisionAsync(long personId, CancellationToken ct = default)
    {
        if (!await db.Projects.AnyAsync(p => p.OwnerId == personId && p.IsInbox, ct))
        {
            db.Projects.Add(new Project { OwnerId = personId, Name = "Inbox", IsInbox = true, Color = "#246fe0", CreateUserId = personId });
        }

        if (!await db.Keywords.AnyAsync(k => k.UserId == personId, ct))
        {
            foreach (var (kind, word) in DefaultKeywords)
            {
                db.Keywords.Add(new UserKeyword { UserId = personId, Kind = kind, Word = word, CreateUserId = personId });
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
