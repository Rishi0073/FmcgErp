using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Setup;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

/// <summary>Display-friendly wrapper — the grid wants kilobytes, not raw bytes.</summary>
public sealed record BackupRow(string Path, string FileName, DateTime CreatedAtUtc, long SizeKb)
{
    public static BackupRow From(BackupFile f) =>
        new(f.Path, f.FileName, f.CreatedAtUtc, f.SizeBytes / 1024);
}

/// <summary>
/// Lets an Admin/Owner take an on-demand backup and restore an earlier one. Restoring replaces
/// the live database for every shop at once — there is only one file, shared by all of them —
/// so the app has to restart afterwards rather than carry on with connections to a file that
/// just changed underneath it.
/// </summary>
public partial class BackupRestoreDialog : Window
{
    private readonly IBackupService _backups;

    public BackupRestoreDialog()
    {
        InitializeComponent();
        _backups = App.Services.GetRequiredService<IBackupService>();
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        Grid.ItemsSource = _backups.GetBackups().Select(BackupRow.From).ToList();
    }

    private async void OnBackupNowClick(object sender, RoutedEventArgs e)
    {
        BackupNowButton.IsEnabled = false;
        StatusText.Text = "";
        try
        {
            var path = await _backups.BackupNowAsync();
            Log.Information("Manual backup written to {Path}", path);
            StatusText.Text = "Backup complete.";
            Refresh();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Manual backup failed");
            MessageBox.Show(this, ex.Message, "Backup failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            BackupNowButton.IsEnabled = true;
        }
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BackupRow row }) return;

        if (MessageBox.Show(this,
                $"Restore the backup from {row.CreatedAtUtc.ToLocalTime():dd MMM yyyy, hh:mm tt}?\n\n" +
                "This replaces the CURRENT data for every shop with what was in that backup. " +
                "Anything entered since then — on any shop — will be gone.\n\n" +
                "The app will close and needs to be reopened afterwards.",
                "Restore backup", MessageBoxButton.YesNo, MessageBoxImage.Warning)
            != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _backups.RestoreAsync(row.Path);
            Log.Information("Restored database from backup {Path}", row.Path);

            MessageBox.Show(this,
                "Restored. FMCG ERP will now close — open it again to continue.",
                "Restore complete", MessageBoxButton.OK, MessageBoxImage.Information);

            // Every open window is holding connections to the file that just got replaced —
            // the only safe way forward is a clean restart, not trying to reload state in place.
            Process.Start(Environment.ProcessPath!);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Restore failed for {Path}", row.Path);
            MessageBox.Show(this, ex.Message, "Restore failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
