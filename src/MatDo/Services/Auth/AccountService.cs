using System.Net.Mail;
using MatDo.Data;
using MatDo.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services;

public sealed record SignInResult(User? User, string? Error);

/// <summary>A message for one field of a form.</summary>
public sealed record FieldError(string Field, string Message);

/// <summary>Accounts: registering (the first account is the administrator), signing in with a lockout after failed attempts, and what a new account gets (its inbox, the keywords).</summary>
public sealed class AccountService(AppDbContext db, PasswordService passwords, PeopleService people)
{
    private const int MaxFailures = 8;

    public static string Normalize(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    public static bool IsEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !email.Contains('@', StringComparison.Ordinal))
        {
            return false;
        }

        return MailAddress.TryCreate(email, out var parsed) && parsed.Address == email.Trim();
    }

    public async Task<bool> AnyUserAsync() => await db.Users.IgnoreQueryFilters().AnyAsync();

    /// <summary>Whether a person has an account: any user but the administrator a headless install seeds (<see cref="Database.SeedAdminAsync(WebApplication)"/>).</summary>
    public async Task<bool> AnyPersonAsync() => await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email != Database.SeededAdminEmail);

    public async Task<SystemSetting> SettingsAsync()
    {
        var s = await db.SystemSettings.FirstOrDefaultAsync(x => x.Id == 1);
        if (s is null)
        {
            s = new SystemSetting { Id = 1 };
            db.SystemSettings.Add(s);
            await db.SaveChangesAsync();
        }

        return s;
    }

    /// <summary>Creates an account with its inbox and the default keywords. The very first account is an administrator.</summary>
    public async Task<(User? User, FieldError? Error)> RegisterAsync(string email, string displayName, string password, string? timeZone = null, UserRole? role = null, string? language = null)
    {
        email = Normalize(email);
        if (!IsEmail(email))
        {
            return (null, new FieldError("Email", Text.T("Account.Email.Invalid")));
        }

        if (PasswordService.Check(password, email) is { } problem)
        {
            return (null, new FieldError("Password", problem));
        }

        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email))
        {
            return (null, new FieldError("Email", Text.T("Account.Email.Taken")));
        }

        var first = !await AnyUserAsync();
        var user = new User
        {
            Email = email,
            PasswordHash = passwords.Hash(password),
            Role = role ?? (first ? UserRole.Admin : UserRole.User),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var name = string.IsNullOrWhiteSpace(displayName) ? email.Split('@')[0] : displayName.Trim();
        await ProvisionAsync(user, name, Dates.IsZone(timeZone) ? timeZone! : "Europe/Berlin", Languages.Normalize(language));
        return (user, null);
    }

    /// <summary>The person of MatDo of a new account (same id): its name, zone and language, its inbox and the default keywords (<see cref="PeopleService"/>).</summary>
    public async Task ProvisionAsync(User user, string displayName, string? timeZone = null, string? language = null)
    {
        await people.EnsureAsync(new Hosting.DoPerson(user.Id, displayName, user.Email, user.IsActive), timeZone, language);
        if (user.CreateUserId is null)
        {
            user.CreateUserId = user.Id;
            await db.SaveChangesAsync();
        }
    }

    public async Task<SignInResult> SignInAsync(string email, string password)
    {
        email = Normalize(email);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user is null)
        {
            passwords.SpendTime(password);
            return new SignInResult(null, Text.T("Account.Login.Wrong"));
        }

        var now = DateTime.UtcNow;
        if (user.LockoutUntil is { } until && until > now)
        {
            return new SignInResult(null, Text.T("Account.LockedOut"));
        }

        if (!passwords.Verify(user.PasswordHash, password))
        {
            user.FailedLogins++;
            if (user.FailedLogins >= MaxFailures)
            {
                user.LockoutUntil = now.AddMinutes(10);
                user.FailedLogins = 0;
            }

            await db.SaveChangesAsync();
            return new SignInResult(null, Text.T("Account.Login.Wrong"));
        }

        if (!user.IsActive)
        {
            return new SignInResult(null, Text.T("Account.Login.Inactive"));
        }

        user.FailedLogins = 0;
        user.LockoutUntil = null;
        user.LastLoginDate = now;
        await db.SaveChangesAsync();
        return new SignInResult(user, null);
    }
}
