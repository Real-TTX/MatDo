using System.Text.Json;
using MatDo.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services.Auth;

/// <summary>
/// The data of an account of the standalone MatDo under the GDPR: the export (Art. 15 and 20, a JSON file) is the account with its settings, MatDo's part
/// (<see cref="PersonDataService"/>: keywords, labels, projects, teams, check-offs, webhooks, devices for notifications), then the sessions, the apps connected through
/// the API for apps and the sign-ins of devices the person decided (and the person of MatIdentity the account is linked with). No secret: no password hash, no token
/// of a session, no ID token, no hash of the token of an app or of a device code. The erasure (Art. 17) runs MatDo's erasure, then deletes the account with its
/// sessions, connected apps and their sign-ins.
/// </summary>
public sealed class AccountDataService(AppDbContext db, PersonDataService person)
{
    /// <summary>The export as JSON (UTF-8).</summary>
    public async Task<byte[]> ExportAsync(long userId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        var mine = await person.ExportAsync(userId, ct);
        var p = mine.Person;
        var export = new Dictionary<string, object?>
        {
            ["format"] = "MatDo export 1",
            ["exportedAt"] = DateTime.UtcNow,
            ["account"] = new
            {
                user.Email,
                DisplayName = p?.DisplayName ?? string.Empty,
                user.Role,
                user.IsActive,
                TimeZone = p?.TimeZone,
                Language = string.IsNullOrEmpty(p?.Language) ? "browser" : p.Language,
                user.Theme,
                user.Scheme,
                p?.AutoCreateProjects,
                p?.AutoCreateLabels,
                p?.ReminderMinutes,
                p?.DigestTime,
                user.CreateDate,
                user.LastLoginDate,
                MatIdentitySubject = user.ExternalSubject,
            },
        };
        foreach (var (name, value) in mine.Parts)
        {
            export[name] = value;
        }

        export["sessions"] = await db.Sessions.AsNoTracking().Where(s => s.UserId == userId)
            .Select(s => new { s.CreateDate, s.LastSeenDate, s.ExpiresDate, s.IsRevoked, s.UserAgent, s.IpAddress }).ToListAsync(ct);
        export["connectedApps"] = await db.AppDevices.AsNoTracking().Where(d => d.UserId == userId).OrderBy(d => d.CreateDate)
            .Select(d => new { d.Client, d.DeviceName, d.CreateDate, d.LastUsedDate, d.LastIpAddress }).ToListAsync(ct);
        export["appSignIns"] = await db.AppDeviceCodes.AsNoTracking().Where(d => d.UserId == userId).OrderBy(d => d.CreateDate)
            .Select(d => new { d.Client, d.DeviceName, d.State, d.CreateDate, Decided = d.UpdateDate, d.FetchedDate }).ToListAsync(ct);
        return JsonSerializer.SerializeToUtf8Bytes(export, PersonDataService.Json);
    }

    /// <summary>Erases the account for good (see the class). The caller checks the password and that it is not the last administrator.</summary>
    public async Task EraseAsync(long userId, CancellationToken ct = default)
    {
        await person.EraseAsync(userId, ct);

        // the account: the database deletes its sessions and connected apps (with the sign-ins the person decided) with it
        await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).ExecuteDeleteAsync(ct);

        // a token of an app of the person stops at once (not after the few seconds it is cached)
        Apps.AppDeviceService.Invalidate();
        SessionService.Invalidate();
    }

    /// <summary>Is the person the last active administrator (who must not go, or nobody can run the installation)?</summary>
    public async Task<bool> IsLastAdminAsync(long userId)
        => await db.Users.AnyAsync(u => u.Id == userId && u.Role == UserRole.Admin && u.IsActive)
           && !await db.Users.AnyAsync(u => u.Id != userId && u.Role == UserRole.Admin && u.IsActive);
}
