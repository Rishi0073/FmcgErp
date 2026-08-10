using FmcgErp.Desktop.Services;
using FmcgErp.Domain;

namespace FmcgErp.Tests;

/// <summary>Swallows print requests and records what was asked for.</summary>
public sealed class FakePrintService : IPrintService
{
    public List<string?> PrintedCopies { get; } = new();

    public Task<bool> PrintThermalAsync(Company company, SalesInvoice invoice,
        string? copyLabel = null, CancellationToken ct = default)
    {
        PrintedCopies.Add(copyLabel);
        return Task.FromResult(true);
    }

    public Task<string> SavePdfAsync(Company company, SalesInvoice invoice,
        CancellationToken ct = default) => Task.FromResult("");

    public Task<string?> GetSettingAsync(int companyId, string key, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    public Task SetSettingAsync(int companyId, string key, string? value,
        CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>
/// Answers every prompt without a window. <see cref="ConfirmAnswer"/> decides destructive
/// actions, so a test can prove both the "yes" and the "cancel" path.
/// </summary>
public sealed class FakeDialogService : IDialogService
{
    public bool ConfirmAnswer { get; set; } = true;
    public List<string> Messages { get; } = new();

    public void Info(string message, string title = "") => Messages.Add(message);
    public void Warn(string message, string title = "") => Messages.Add(message);
    public void Error(string message, string title = "") => Messages.Add(message);

    public bool Confirm(string message, string title = "")
    {
        Messages.Add(message);
        return ConfirmAnswer;
    }
}
