using ClamAVGui.App.Services;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed partial class QuarantineViewModel : ViewModelBase
{
    private readonly IQuarantineService _quarantineService;
    private readonly IFileDialogService _fileDialogService;
    private readonly INotificationService _notificationService;

    [ObservableProperty] private List<QuarantineItem> _items = [];

    public QuarantineViewModel(
        IQuarantineService quarantineService,
        IFileDialogService fileDialogService,
        INotificationService notificationService)
    {
        _quarantineService = quarantineService;
        _fileDialogService = fileDialogService;
        _notificationService = notificationService;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        try { Items = (await _quarantineService.LoadItemsAsync()).ToList(); }
        catch (Exception ex) { await _notificationService.ShowAsync("Quarantine", ex.Message, NotificationSeverity.Error); }
    }

    [RelayCommand]
    public async Task RestoreItemAsync(QuarantineItem? item)
    {
        if (item == null) return;

        if (!await ReviewDialog.ShowAsync("Restore this file?",
            $"This file was flagged as {item.ThreatName}. Restoring it may put your system at risk.\n\n{item.OriginalPath}", "Restore")) return;
        try
        {
            string? destination = item.OriginalPath;
            if (string.IsNullOrWhiteSpace(destination) ||
                string.Equals(destination, "Unknown", StringComparison.OrdinalIgnoreCase) || File.Exists(destination))
            {
                var name = Path.GetFileName(item.OriginalPath);
                destination = await _fileDialogService.SaveFileAsync("Choose an unused restore destination",
                    string.IsNullOrWhiteSpace(name) || string.Equals(name, "Unknown", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetFileName(item.QuarantinePath) : name);
                if (string.IsNullOrWhiteSpace(destination)) return;
            }

            await _quarantineService.RestoreItemAsync(item.Id, destination);
            Items = Items.Where(i => i.Id != item.Id).ToList();
            await _notificationService.ShowAsync("File Restored", $"Restored file to {destination}");
        }
        catch (Exception ex)
        {
            await _notificationService.ShowAsync("Restore Error", ex.Message, NotificationSeverity.Error);
        }
    }

    [RelayCommand]
    public async Task DeleteItemAsync(QuarantineItem? item)
    {
        if (item == null) return;
        try
        {
            if (!await ReviewDialog.ShowAsync("Delete quarantined file?",
                $"This permanently deletes the quarantined copy. This action cannot be undone.\n\n{item.OriginalPath}", "Delete")) return;
            await _quarantineService.DeleteItemAsync(item.Id);
            Items = Items.Where(i => i.Id != item.Id).ToList();
            await _notificationService.ShowAsync("File Deleted", "Quarantined item permanently deleted.");
        }
        catch (Exception ex)
        {
            await _notificationService.ShowAsync("Delete Error", ex.Message, NotificationSeverity.Error);
        }
    }
}
