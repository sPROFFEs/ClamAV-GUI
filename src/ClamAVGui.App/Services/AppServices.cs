using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;

namespace ClamAVGui.App.Services;

public sealed class AvaloniaFileDialogService(INotificationService notifications) : IFileDialogService
{
    private static TopLevel? GetTopLevel() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    private static string GetPath(IStorageItem item) =>
        LocalStoragePath.Resolve(item.Path) ??
        throw new NotSupportedException("The selected item does not provide a local or network filesystem path.");

    private async Task<T> PickAsync<T>(Func<TopLevel, Task<T>> picker, T fallback)
    {
        var topLevel = GetTopLevel();
        if (topLevel == null) return fallback;
        try { return await picker(topLevel); }
        catch (Exception ex)
        {
            await notifications.ShowAsync("Selection failed", ex.Message, NotificationSeverity.Error);
            return fallback;
        }
    }

    public Task<string?> SelectFileAsync(string title = "Select File", string? filter = null) =>
        PickAsync<string?>(async topLevel =>
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title, AllowMultiple = false
            });
            return files.Count > 0 ? GetPath(files[0]) : null;
        }, null);

    public Task<IReadOnlyList<string>> SelectFilesAsync(string title = "Select Files", string? filter = null) =>
        PickAsync<IReadOnlyList<string>>(async topLevel =>
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title, AllowMultiple = true
            });
            return files.Select(GetPath).ToList();
        }, Array.Empty<string>());

    public Task<string?> SelectFolderAsync(string title = "Select Folder") =>
        PickAsync<string?>(async topLevel =>
        {
            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title, AllowMultiple = false
            });
            return folders.Count > 0 ? GetPath(folders[0]) : null;
        }, null);

    public Task<string?> SaveFileAsync(string title = "Save File", string? defaultName = null, string? filter = null) =>
        PickAsync<string?>(async topLevel =>
        {
            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title, SuggestedFileName = defaultName
            });
            return file == null ? null : GetPath(file);
        }, null);
}
public sealed class AvaloniaNotificationService : INotificationService
{
    public event Action<string, string, NotificationSeverity>? NotificationReceived;

    public Task ShowAsync(string title, string message, NotificationSeverity severity = NotificationSeverity.Information, CancellationToken cancellationToken = default)
    {
        NotificationReceived?.Invoke(title, message, severity);
        return Task.CompletedTask;
    }
}
