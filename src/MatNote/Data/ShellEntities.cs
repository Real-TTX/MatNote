namespace MatNote.Data;

public enum UserRole
{
    Admin = 1,
    User = 2,
}

public sealed class User : SoftEntity
{
    /// <summary>The name to sign in with; unique, compared without regard to case.</summary>
    public string Username { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string? Email { get; set; }

    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.User;

    public bool IsActive { get; set; } = true;

    /// <summary>Set when an administrator chose the password: the person has to choose their own after the first sign-in.</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>The secret of the authenticator app, protected with the data protection keys (never plain text).</summary>
    public string? TotpSecret { get; set; }

    public bool TotpEnabled { get; set; }

    /// <summary>The time step of the last accepted code: a code is valid once.</summary>
    public long TotpLastStep { get; set; }

    /// <summary>The hashes of the recovery codes that are not used yet, as a JSON array.</summary>
    public string? RecoveryCodes { get; set; }

    public int FailedLogins { get; set; }

    public DateTime? LockoutUntil { get; set; }

    public DateTime? LastLoginDate { get; set; }

    /// <summary>system, light or dark.</summary>
    public string Theme { get; set; } = "system";

    /// <summary>standard, paper, contrast or oled.</summary>
    public string Scheme { get; set; } = "standard";
}

/// <summary>A signed-in browser. The cookie carries the <see cref="Token"/>; the session lives in the database, so it survives a restart of the container.</summary>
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
}

/// <summary>
/// A device signed in to the API for apps (MatNote's desktop app, <c>/api/apps/v1</c>; MatNote docs/CLOUD-MODULE.md 6.1): it carries a bearer token (<c>mno_…</c>)
/// of which only the SHA-256 is kept. Removed for good when the person disconnects it (Account › Connected apps), when the same client and device name sign in
/// again, or with the account.
/// </summary>
public sealed class AppDevice : Entity
{
    /// <summary>The account (no foreign key: see <see cref="AppDbContext"/>).</summary>
    public long UserId { get; set; }

    /// <summary>The app as it names itself (<c>matnote-desktop</c>; <c>thixnote</c> while it is still called ThixNote).</summary>
    public string Client { get; set; } = string.Empty;

    /// <summary>The name the device gave itself ("ANNA-PC").</summary>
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
/// A device sign-in that runs (RFC 8628 in short): the device polls with its secret device code (only its SHA-256 is kept), the person allows or denies the code
/// they see (<see cref="UserCode"/>, <c>WXYZ-1234</c>) on <c>/Account/Apps/Link</c>. Allowed, the device fetches its token once (<see cref="FetchedDate"/>). The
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

public enum BackupStatus
{
    Running = 0,
    Succeeded = 1,
    Failed = 2,
}

/// <summary>One run of a backup (the history; the backups themselves are the files at the target).</summary>
public sealed class BackupRun : Entity
{
    public string ScheduleId { get; set; } = string.Empty;

    public string ScheduleName { get; set; } = string.Empty;

    public string TargetName { get; set; } = string.Empty;

    /// <summary>manual or scheduled.</summary>
    public string Trigger { get; set; } = "manual";

    public DateTime StartDate { get; set; }

    public DateTime? EndDate { get; set; }

    public BackupStatus Status { get; set; }

    public string? Message { get; set; }

    public string? FileName { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>How many old backups the retention removed after this run.</summary>
    public int Removed { get; set; }
}
