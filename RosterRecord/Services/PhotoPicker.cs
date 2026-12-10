namespace RosterRecord.Services;

/// <summary>
/// Picks a picture from the photo library (iOS: the Photos picker, Android: the system photo picker),
/// not from the Files app.
/// </summary>
public static class PhotoPicker
{
    public static Task<FileResult?> PickAsync(string title) =>
        MediaPicker.Default.PickPhotoAsync(new MediaPickerOptions { Title = title });
}
