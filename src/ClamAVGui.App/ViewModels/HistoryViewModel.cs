using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClamAVGui.App.Services;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed partial class HistoryViewModel(IHistoryService history, IFileDialogService dialogs,
    INotificationService notifications) : ViewModelBase
{
    private IReadOnlyList<HistoryEvent> _allEvents = [];
    private static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private string _filterType = "All";
    [ObservableProperty] private List<HistoryEvent> _events = [];
    public IReadOnlyList<string> FilterTypes { get; } =
        ["All", "Detections", "Scan", "Update", "Definitions Checked", "Update Failed", "Config Initialized"];

    [RelayCommand]
    public Task LoadHistoryAsync() => RunAsync(async () =>
    {
        _allEvents = await history.LoadHistoryAsync();
        ApplyFilter();
    });

    [RelayCommand]
    public Task DeleteEventAsync(HistoryEvent? item) => RunAsync(async () =>
    {
        if (item == null || !await ReviewDialog.ShowAsync("Delete this history entry?",
            "The event and its saved report will be permanently deleted.", "Delete")) return;
        await history.DeleteHistoryEventAsync(item.Id);
        _allEvents = _allEvents.Where(e => e.Id != item.Id).ToList();
        ApplyFilter();
    });

    [RelayCommand]
    public Task ClearHistoryAsync() => RunAsync(async () =>
    {
        if (!await ReviewDialog.ShowAsync("Clear protection history?",
            "All history entries and saved reports will be permanently deleted, including entries hidden by filters. Quarantined files will be kept.",
            "Clear all")) return;
        await history.ClearHistoryAsync();
        _allEvents = [];
        Events = [];
    });

    [RelayCommand]
    public Task ViewEventAsync(HistoryEvent? item) => RunAsync(async () =>
    {
        if (item == null) return;
        if (item.Report is not { } report)
        {
            await ReviewDialog.ShowAsync(item.EventType, item.Details);
            return;
        }
        var text = new StringBuilder()
            .AppendLine($"{report.Origin} · {report.Backend} · {report.FinishedAt.ToLocalTime():g}");
        if (report.Statistics is { } stats)
            text.AppendLine($"Files scanned: {stats.ScannedFiles}     Infected: {stats.InfectedFiles}     {stats.TimeTaken}");
        if (report.Detections.Count > 0)
        {
            text.AppendLine().AppendLine("Detections");
            foreach (var detection in report.Detections)
                text.AppendLine($"{detection.ThreatName} · {(detection.Quarantined ? "Quarantined during scan" : "Detected")}")
                    .AppendLine(detection.FilePath);
        }
        if (report.Errors.Count > 0)
            text.AppendLine().AppendLine("Errors and warnings").AppendLine(string.Join(Environment.NewLine, report.Errors));
        text.AppendLine().AppendLine("Scan targets");
        foreach (var target in report.Targets) text.AppendLine(target.Path);
        await ReviewDialog.ShowAsync($"Scan report · {report.Verdict}", text.ToString());
    });

    [RelayCommand]
    public Task ExportReportAsync(HistoryEvent? item) => RunAsync(async () =>
    {
        if (item?.Report is not { } report) return;
        var path = await dialogs.SaveFileAsync("Export scan report", $"ClamAV_Scan_{report.FinishedAt:yyyyMMdd_HHmmss}.json");
        if (string.IsNullOrWhiteSpace(path)) return;
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, ReportJson));
        await notifications.ShowAsync("Scan report", "Report exported to JSON.");
    });

    [RelayCommand]
    public Task ExportJsonAsync() => ExportAsync("json", history.ExportAsJsonAsync);

    [RelayCommand]
    public Task ExportCsvAsync() => ExportAsync("csv", history.ExportAsCsvAsync);

    private Task ExportAsync(string format, Func<string, CancellationToken, Task> export) => RunAsync(async () =>
    {
        var path = await dialogs.SaveFileAsync("Export all history", $"ClamAV_History_{DateTime.UtcNow:yyyyMMdd_HHmmss}.{format}");
        if (string.IsNullOrWhiteSpace(path)) return;
        await export(path, CancellationToken.None);
        await notifications.ShowAsync("Export complete", $"History exported to {format.ToUpperInvariant()}.");
    });

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { await notifications.ShowAsync("History", ex.Message, NotificationSeverity.Error); }
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();
    partial void OnFilterTypeChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = _allEvents.AsEnumerable();
        if (FilterType == "Detections")
            query = query.Where(e => e.Report?.Verdict == ScanVerdict.Infected || e.Report?.Detections.Count > 0);
        else if (!string.IsNullOrWhiteSpace(FilterType) && FilterType != "All")
            query = query.Where(e => string.Equals(e.EventType, FilterType, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(FilterText))
        {
            bool Matches(string? text) => text?.Contains(FilterText.Trim(), StringComparison.OrdinalIgnoreCase) == true;
            query = query.Where(e => Matches(e.Details) || Matches(e.EventType) ||
                e.Report?.Detections.Any(d => Matches(d.ThreatName) || Matches(d.FilePath)) == true ||
                e.Report?.Errors.Any(Matches) == true || e.Report?.Targets.Any(t => Matches(t.Path)) == true);
        }
        Events = query.ToList();
    }
}
