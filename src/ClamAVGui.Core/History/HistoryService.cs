using System.Text;
using ClamAVGui.Core.Services;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.History;

public sealed class HistoryService : IHistoryService
{
    private readonly string _historyFilePath;

    public HistoryService(string storageDirectory)
    {
        Directory.CreateDirectory(storageDirectory);
        _historyFilePath = Path.Combine(storageDirectory, "history.json");
    }

    public async Task<IReadOnlyList<HistoryEvent>> LoadHistoryAsync(CancellationToken cancellationToken = default)
        => await JsonStore.ReadListAsync<HistoryEvent>(_historyFilePath, cancellationToken);

    public Task LogEventAsync(string eventType, string details, CancellationToken cancellationToken = default) =>
        AppendAsync(new HistoryEvent { EventType = eventType, Details = details }, cancellationToken);

    public Task LogScanReportAsync(ScanReport report, CancellationToken cancellationToken = default) =>
        AppendAsync(new HistoryEvent
        {
            Timestamp = report.FinishedAt.UtcDateTime,
            EventType = "Scan",
            Details = $"{report.Verdict} · {report.Origin} · {report.Detections.Count} detections · " +
                (report.Targets.Count == 1 ? report.Targets[0].Path : $"{report.Targets.Count} targets"),
            Report = report
        }, cancellationToken);

    private async Task AppendAsync(HistoryEvent ev, CancellationToken token)
    {
        using var lease = await JsonStore.LockAsync(_historyFilePath, token).ConfigureAwait(false);
        var events = await JsonStore.ReadListAsync<HistoryEvent>(_historyFilePath, token).ConfigureAwait(false);
        events.Insert(0, ev);
        await JsonStore.WriteAsync(_historyFilePath, events, token).ConfigureAwait(false);
    }

    public Task PruneBeforeAsync(DateTime cutoff, CancellationToken cancellationToken = default) =>
        RemoveAsync(item => item.Timestamp < cutoff, cancellationToken);

    public Task DeleteHistoryEventAsync(Guid eventId, CancellationToken cancellationToken = default) =>
        RemoveAsync(item => item.Id == eventId, cancellationToken);

    private async Task RemoveAsync(Predicate<HistoryEvent> matches, CancellationToken token)
    {
        using var lease = await JsonStore.LockAsync(_historyFilePath, token).ConfigureAwait(false);
        var events = await JsonStore.ReadListAsync<HistoryEvent>(_historyFilePath, token).ConfigureAwait(false);
        if (events.RemoveAll(matches) > 0)
            await JsonStore.WriteAsync(_historyFilePath, events, token).ConfigureAwait(false);
    }

    public async Task ClearHistoryAsync(CancellationToken cancellationToken = default)
    {
        using var lease = await JsonStore.LockAsync(_historyFilePath, cancellationToken);
        File.Delete(_historyFilePath);
    }

    public async Task ExportAsJsonAsync(string outputPath, CancellationToken cancellationToken = default)
    {
        var events = await LoadHistoryAsync(cancellationToken);
        await JsonStore.WriteAsync(outputPath, events, cancellationToken, indent: true);
    }

    public async Task ExportAsCsvAsync(string outputPath, CancellationToken cancellationToken = default)
    {
        var events = await LoadHistoryAsync(cancellationToken);
        var sb = new StringBuilder();
        sb.AppendLine("Id,Timestamp,EventType,Details");

        foreach (var item in events)
        {
            sb.Append('"').Append(item.Id).Append("\",");
            sb.Append('"').Append(item.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")).Append("\",");
            sb.Append('"').Append(EscapeCsv(item.EventType)).Append("\",");
            sb.Append('"').Append(EscapeCsv(item.Details)).Append('"').AppendLine();
        }

        await File.WriteAllTextAsync(outputPath, sb.ToString(), Encoding.UTF8, cancellationToken);
    }

    private static string EscapeCsv(string value) => (value ?? string.Empty).Replace("\"", "\"\"");
}
