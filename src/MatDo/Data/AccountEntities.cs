namespace MatDo.Data;

// The accounts of the standalone MatDo: who signs in, their sessions, the devices of the API for apps and the settings of the installation. They live in the
// schema public with the shell's own migration history (AppDbContext); the product's data is MatDo.Web's (MatDoDb, schema matdo), where a person of this
// account is the row of matdo."Person" with the same id (MatDesign docs/PRODUCT-MODULES.md section 2).

public enum UserRole
{
    Admin = 1,
    User = 2,
}

/// <summary>An account of the standalone MatDo: what signing in needs. What MatDo keeps about the person beside it (name, zone, language, the automatic projects
/// and labels, reminders, digest) is the <see cref="Person"/> of the same id.</summary>
public sealed class User : SoftEntity
{
    /// <summary>The address to sign in with; unique, stored in lower case.</summary>
    public string Email { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.User;

    public bool IsActive { get; set; } = true;

    public int FailedLogins { get; set; }

    public DateTime? LockoutUntil { get; set; }

    public DateTime? LastLoginDate { get; set; }

    /// <summary>system, light or dark.</summary>
    public string Theme { get; set; } = "system";

    /// <summary>standard, paper, contrast or oled.</summary>
    public string Scheme { get; set; } = "standard";

    /// <summary>The person of MatIdentity (the claim <c>sub</c>) this account is linked with; null = a local account only.</summary>
    public string? ExternalSubject { get; set; }
}

/// <summary>A signed-in browser. The cookie carries the <see cref="Token"/>; the session lives in the database.</summary>
public sealed class UserSession : Entity
{
    public Guid Token { get; set; } = Guid.NewGuid();

    public long UserId { get; set; }

    public User? User { get; set; }

    public DateTime LastSeenDate { get; set; }

    public DateTime ExpiresDate { get; set; }

    public bool IsRevoked { get; set; }

    public string? UserAgent { get; set; }

    public string? IpAddress { get; set; }

    /// <summary>The ID token of a sign-in through MatIdentity (for the sign-out there); null for a local sign-in. A secret: never exported.</summary>
    public string? IdentityToken { get; set; }

    /// <summary>The session of MatIdentity (the claim <c>sid</c>) this session started with: the back-channel logout ends it by this.</summary>
    public string? IdentitySessionId { get; set; }
}

/// <summary>
/// A device signed in to the API for apps (ThixDo on a computer or a phone, <c>/api/apps/v1</c>): it carries a bearer token (<c>mdo_…</c>) of which only the
/// SHA-256 is kept. Removed for good when the person disconnects it ("Verbundene Apps"), when the same client and device name sign in again, or with the account.
/// </summary>
public sealed class AppDevice : Entity
{
    public long UserId { get; set; }

    public User? User { get; set; }

    /// <summary>The app: <c>thixdo</c> (ThixDo, the desktop app) or <c>matdo-ios</c> (the iPhone app; <c>thixdo-ios</c> before it was named MatDo).</summary>
    public string Client { get; set; } = string.Empty;

    /// <summary>The name the device gave itself ("ANNA-PC", "Annas iPhone").</summary>
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>SHA-256 of the token (hex, lower case). The token itself is handed to the device once and never kept. A secret: never exported.</summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTime? LastUsedDate { get; set; }

    public string? LastIpAddress { get; set; }
}

/// <summary>Where a device sign-in stands: waiting for the person, allowed, or denied.</summary>
public enum AppDeviceCodeState
{
    Pending = 0,
    Allowed = 1,
    Denied = 2,
}

/// <summary>
/// A device sign-in that runs (RFC 8628 in short): the device polls with its secret device code (only its SHA-256 is kept), the person allows or denies the code they
/// see (<see cref="UserCode"/>, <c>WXYZ-1234</c>) on <c>/Account/Apps/Link</c>. Allowed, the device fetches its token once (<see cref="FetchedDate"/>). The
/// housekeeping removes it a day after it expired.
/// </summary>
public sealed class AppDeviceCode : Entity
{
    /// <summary>SHA-256 of the device code (hex). A secret: never exported.</summary>
    public string DeviceCodeHash { get; set; } = string.Empty;

    public string UserCode { get; set; } = string.Empty;

    public string Client { get; set; } = string.Empty;

    public string DeviceName { get; set; } = string.Empty;

    public DateTime ExpiresDate { get; set; }

    public AppDeviceCodeState State { get; set; } = AppDeviceCodeState.Pending;

    /// <summary>The person who allowed or denied it.</summary>
    public long? UserId { get; set; }

    /// <summary>When the device fetched its token (only once).</summary>
    public DateTime? FetchedDate { get; set; }
}

/// <summary>The settings of the whole installation (one row, Id 1). The key pair of the push is the product's (<see cref="DoSetting"/>).</summary>
public sealed class SystemSetting : Entity
{
    /// <summary>Whether anyone may create an account. Closed until an administrator opens it (Administration → System): the first account of an installation can always
    /// sign up (it becomes the administrator), after it the administrators create the accounts.</summary>
    public bool RegistrationOpen { get; set; }

    /// <summary>The address the app is reached at from outside (for the webhook addresses shown to a person); empty = the address of the request.</summary>
    public string? PublicUrl { get; set; }

    /// <summary>The look of MatUi for everybody (COLOR-12, <c>data-look</c>): <c>airy</c> (the default), <c>depth</c> or <c>standard</c> (the flat look). See <see cref="Services.AppLook"/>.</summary>
    public string Look { get; set; } = Services.AppLook.Default;
}
