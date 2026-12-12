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
