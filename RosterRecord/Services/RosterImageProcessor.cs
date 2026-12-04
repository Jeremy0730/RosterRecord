namespace RosterRecord.Services;

/// <summary>
/// Prepares roster photos for Gemini: applies EXIF orientation, downsizes, and crops the table
/// region from the full-resolution original. All methods return null on failure (or on platforms
/// without an implementation) so callers can fall back to the original bytes.
/// </summary>
/// <remarks>
/// Coordinates are normalized (0..1) in the UPRIGHT image, i.e. as the photo is displayed.
/// Phone photos are usually stored rotated with an EXIF orientation tag, so the rectangle is
/// mapped back to raw pixel space before cropping, and the crop is rotated upright afterwards.
/// </remarks>
public static class RosterImageProcessor
{
    private const int JpegQuality = 90;

    /// <summary>Upright JPEG whose longest side is at most <paramref name="maxDim"/>.</summary>
    public static byte[]? TryMakeUpright(byte[] original, int maxDim) =>
        TryCropUpright(original, 0, 0, 1, 1, maxDim);

    /// <summary>Crops the upright rectangle (x0,y0)-(x1,y1) and returns an upright JPEG, longest side ≤ maxDim.</summary>
    public static byte[]? TryCropUpright(byte[] original, double x0, double y0, double x1, double y1, int maxDim)
    {
        try
        {
            if (original.Length == 0 || x1 <= x0 || y1 <= y0)
                return null;
            return CropCore(original, x0, y0, x1, y1, maxDim);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>EXIF orientation: 1 = normal, 3 = 180°, 6 = display rotated 90° CW, 8 = 90° CCW.</summary>
    private static (double X0, double Y0, double X1, double Y1) ToRaw(
        int orientation, double x0, double y0, double x1, double y1) => orientation switch
    {
        3 => (1 - x1, 1 - y1, 1 - x0, 1 - y0),
        6 => (y0, 1 - x1, y1, 1 - x0),
        8 => (1 - y1, x0, 1 - y0, x1),
        _ => (x0, y0, x1, y1),
    };

#if ANDROID
    private static byte[]? CropCore(byte[] original, double x0, double y0, double x1, double y1, int maxDim)
    {
        var orientation = ReadOrientation(original);
        var (rx0, ry0, rx1, ry1) = ToRaw(orientation, x0, y0, x1, y1);

        var bounds = new Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
        Android.Graphics.BitmapFactory.DecodeByteArray(original, 0, original.Length, bounds);
        int w = bounds.OutWidth, h = bounds.OutHeight;
        if (w <= 0 || h <= 0)
            return null;

        var rect = new Android.Graphics.Rect(
            (int)Math.Floor(rx0 * w), (int)Math.Floor(ry0 * h),
            (int)Math.Ceiling(rx1 * w), (int)Math.Ceiling(ry1 * h));
        rect.Intersect(0, 0, w, h);
        if (rect.Width() <= 1 || rect.Height() <= 1)
            return null;

        // Decode only the region, subsampled by a power of two that keeps it ≥ maxDim.
        var sample = 1;
        while (Math.Max(rect.Width(), rect.Height()) / (sample * 2) >= maxDim)
            sample *= 2;
        var opts = new Android.Graphics.BitmapFactory.Options { InSampleSize = sample };

        Android.Graphics.Bitmap? bmp;
#pragma warning disable CA1422 // NewInstance(byte[]) is deprecated on API 31+ but still works
        using (var decoder = Android.Graphics.BitmapRegionDecoder.NewInstance(original, 0, original.Length, false))
#pragma warning restore CA1422
        {
            bmp = decoder?.DecodeRegion(rect, opts);
        }
        if (bmp is null)
            return null;

        // Exact downsize + rotate upright in one transform.
        var scale = Math.Min(1f, (float)maxDim / Math.Max(bmp.Width, bmp.Height));
        var matrix = new Android.Graphics.Matrix();
        matrix.PostScale(scale, scale);
        var degrees = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        if (degrees != 0)
            matrix.PostRotate(degrees);

        var upright = Android.Graphics.Bitmap.CreateBitmap(bmp, 0, 0, bmp.Width, bmp.Height, matrix, true);
        try
        {
            using var ms = new MemoryStream();
            upright.Compress(Android.Graphics.Bitmap.CompressFormat.Jpeg!, JpegQuality, ms);
            return ms.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(upright, bmp))
                upright.Recycle();
            bmp.Recycle();
        }
    }

    private static int ReadOrientation(byte[] bytes)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(24))
            return 1;
        try
        {
            using var stream = new MemoryStream(bytes);
            var exif = new Android.Media.ExifInterface(stream);
            return exif.GetAttributeInt(Android.Media.ExifInterface.TagOrientation, 1);
        }
        catch
        {
            return 1;
        }
    }

#elif IOS || MACCATALYST
    private static byte[]? CropCore(byte[] original, double x0, double y0, double x1, double y1, int maxDim)
    {
        using var data = Foundation.NSData.FromArray(original);
        using var image = UIKit.UIImage.LoadFromData(data);
        var cg = image?.CGImage;
        if (image is null || cg is null)
            return null;

        var orientation = image.Orientation switch
        {
            UIKit.UIImageOrientation.Down => 3,
            UIKit.UIImageOrientation.Right => 6,
            UIKit.UIImageOrientation.Left => 8,
            _ => 1,
        };
        var (rx0, ry0, rx1, ry1) = ToRaw(orientation, x0, y0, x1, y1);

        double w = cg.Width, h = cg.Height;
        var rect = new CoreGraphics.CGRect(
            Math.Floor(rx0 * w), Math.Floor(ry0 * h),
            Math.Ceiling((rx1 - rx0) * w), Math.Ceiling((ry1 - ry0) * h));
        rect = CoreGraphics.CGRect.Intersect(rect, new CoreGraphics.CGRect(0, 0, w, h));
        if (rect.Width <= 1 || rect.Height <= 1)
            return null;

        using var cropped = cg.WithImageInRect(rect);
        if (cropped is null)
            return null;

        // Re-attach the orientation and render upright at the target size.
        using var oriented = UIKit.UIImage.FromImage(cropped, 1, image.Orientation);
        var size = oriented.Size;
        var scale = Math.Min(1.0, maxDim / Math.Max(size.Width, size.Height));
        var target = new CoreGraphics.CGSize(Math.Round(size.Width * scale), Math.Round(size.Height * scale));

        var format = UIKit.UIGraphicsImageRendererFormat.DefaultFormat;
        format.Scale = 1;
        format.Opaque = true;
        using var renderer = new UIKit.UIGraphicsImageRenderer(target, format);
        using var upright = renderer.CreateImage(_ => oriented.Draw(new CoreGraphics.CGRect(0, 0, target.Width, target.Height)));
        using var jpeg = upright.AsJPEG(JpegQuality / 100f);
        return jpeg?.ToArray();
    }

#else
    private static byte[]? CropCore(byte[] original, double x0, double y0, double x1, double y1, int maxDim) => null;
#endif
}
