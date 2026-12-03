namespace RosterRecord.Services;

public static class RosterFileTypes
{
    public static FilePickerFileType Backup { get; } = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        { DevicePlatform.WinUI, new[] { ".roster" } },
        { DevicePlatform.Android, new[] { "application/zip", "application/octet-stream", "*/*" } },
        { DevicePlatform.iOS, new[] { "public.zip", "public.data", "public.item" } },
        { DevicePlatform.MacCatalyst, new[] { "public.zip", "public.data" } },
    });
}
