namespace RosterRecord.Services;

/// <summary>
/// Picks a picture from the photo library (iOS: the Photos picker, Android: the system photo picker),
/// not from the Files app.
/// </summary>
public static class PhotoPicker
{
    public static async Task<FileResult?> PickAsync(string title)
    {
        var results = await MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions { Title = title });
        return results?.FirstOrDefault();
    }
}
