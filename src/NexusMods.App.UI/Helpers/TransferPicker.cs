using Avalonia.Platform.Storage;

namespace NexusMods.App.UI.Helpers;

internal static class TransferPicker
{
    internal static async Task<string?> PickAsync(IStorageProvider storage, string extension, string title, bool save)
    {
        var type = new FilePickerFileType(title) { Patterns = [$"*.{extension}"] };
        using var item = save
            ? await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                FileTypeChoices = [type],
                SuggestedFileName = $"NMA2-{DateTime.Now:yyyyMMdd-HHmm}.{extension}",
                DefaultExtension = extension,
                ShowOverwritePrompt = true,
            }).ConfigureAwait(true)
            : (await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                FileTypeFilter = [type],
                AllowMultiple = false,
            }).ConfigureAwait(true)).SingleOrDefault();

        if (item is null) return null;
        var file = item.TryGetLocalPath();
        if (file is null || !Path.GetExtension(file).Equals("." + extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        return file;
    }
}
