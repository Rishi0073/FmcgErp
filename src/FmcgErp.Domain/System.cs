namespace FmcgErp.Domain;

public class User
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Username { get; set; } = "";
    public string FullName { get; set; } = "";

    /// <summary>PBKDF2 hash; the plain password is never stored.</summary>
    public string PasswordHash { get; set; } = "";
    public string PasswordSalt { get; set; } = "";

    /// <summary>Optional 4-6 digit quick-login PIN, hashed with the same scheme as the password.</summary>
    public string? PinHash { get; set; }
    public string? PinSalt { get; set; }

    public UserRole Role { get; set; } = UserRole.Cashier;
    public bool IsActive { get; set; } = true;
    public DateTime? LastLoginUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Per-company, per-financial-year invoice numbering, e.g. INV/2026-27/00042.</summary>
public class NumberSeries
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    /// <summary>Document kind the series belongs to, e.g. "SalesInvoice".</summary>
    public string DocumentType { get; set; } = "";
    public string FinancialYear { get; set; } = "";
    public string Prefix { get; set; } = "";
    public int NextNumber { get; set; } = 1;
    public int PadWidth { get; set; } = 5;
}

public class AppSetting
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Key { get; set; } = "";
    public string? Value { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public int CompanyId { get; set; }
    public int? UserId { get; set; }
    public string Action { get; set; } = "";
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? Details { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
}
