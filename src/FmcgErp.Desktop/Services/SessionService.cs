using FmcgErp.Domain;

namespace FmcgErp.Desktop.Services;

/// <summary>Who is signed in, which company's books are open, and which godown they bill from.</summary>
public interface ISessionService
{
    User? User { get; }
    Company? Company { get; }
    Warehouse? Warehouse { get; }

    int CompanyId { get; }
    int WarehouseId { get; }
    bool IsSignedIn { get; }

    /// <summary>False for an unregistered business — bills are then plain totals with no tax.</summary>
    bool IsGstEnabled { get; }

    void SignIn(User user, Company company, Warehouse warehouse);
    void SignOut();
    bool Can(UserRole minimumRole);
}

public class SessionService : ISessionService
{
    public User? User { get; private set; }
    public Company? Company { get; private set; }
    public Warehouse? Warehouse { get; private set; }

    public int CompanyId => Company?.Id ?? 0;
    public int WarehouseId => Warehouse?.Id ?? 0;
    public bool IsSignedIn => User is not null;
    public bool IsGstEnabled => Company?.IsGstEnabled ?? false;

    public void SignIn(User user, Company company, Warehouse warehouse)
    {
        User = user;
        Company = company;
        Warehouse = warehouse;
    }

    public void SignOut()
    {
        User = null;
        Company = null;
        Warehouse = null;
    }

    /// <summary>
    /// Roles are ranked, with Owner as 1 and WarehouseStaff as 5, so "at least Manager" is a
    /// numeric comparison rather than a list of allowed roles at every call site.
    /// </summary>
    public bool Can(UserRole minimumRole) =>
        User is not null && (int)User.Role <= (int)minimumRole;
}
