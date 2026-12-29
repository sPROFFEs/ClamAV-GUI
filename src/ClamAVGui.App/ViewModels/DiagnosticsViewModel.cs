using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using ClamAVGui.Platform.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed partial class DiagnosticsViewModel(IDiagnosticsService diagnostics,
    INotificationService notifications, IFileDialogService dialogs) : ViewModelBase
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanExport))]
    private DiagnosticsReport? _report;

    [ObservableProperty]
    private string _formattedReport = "Run a health check to see the status of ClamAV.";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanExport))]
    private bool _isBusy;

    public bool CanExport => Report != null && !IsBusy;

    [RelayCommand]
    public async Task RefreshReportAsync()
    {
        IsBusy = true;
        try
        {
            Report = await diagnostics.CollectReportAsync();
            FormattedReport = diagnostics.FormatReport(Report);
        }
        catch (Exception ex)
        {
            Report = null;
            FormattedReport = $"Could not collect diagnostics. {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public Task CopyRedactedReportAsync() => CopyAsync(true);

    [RelayCommand]
    public Task CopyFullReportAsync() => CopyAsync(false);

    private async Task CopyAsync(bool redact)
    {
        if (Report == null) return;
        try
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
                desktop.MainWindow?.Clipboard is not { } clipboard)
                throw new InvalidOperationException("The system clipboard is unavailable.");
            await clipboard.SetTextAsync(diagnostics.FormatReport(Report, redact));
            await notifications.ShowAsync("Copied", redact ? "Redacted diagnostics copied." : "Full diagnostics copied, including local paths.");
        }
        catch (Exception ex) { await notifications.ShowAsync("Cannot copy diagnostics", ex.Message, NotificationSeverity.Error); }
    }

    [RelayCommand]
    public async Task SaveRedactedReportAsync()
    {
        if (Report is not { } report) return;
        try
        {
            var path = await dialogs.SaveFileAsync("Save redacted diagnostics", $"ClamAV_Diagnostics_{report.CollectedUtc:yyyyMMdd_HHmmss}.txt");
            if (string.IsNullOrEmpty(path)) return;
            await File.WriteAllTextAsync(path, diagnostics.FormatReport(report));
            await notifications.ShowAsync("Diagnostics saved", path);
        }
        catch (Exception ex) { await notifications.ShowAsync("Cannot save diagnostics", ex.Message, NotificationSeverity.Error); }
    }
}
