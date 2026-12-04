using Microsoft.Maui.Controls.Shapes;

namespace RosterRecord.Pages.Controls;

/// <summary>
/// Small "估" tag shown next to hours that still come from the roster estimate
/// (not yet corrected from the punch card). Bind IsVisible to IsEstimated / HasEstimated.
/// </summary>
public class EstimateBadge : Border
{
    /// <summary>Badge text for the current language; set by <see cref="Services.LocalizationService"/>.</summary>
    public static string MarkText { get; set; } = "估";

    public EstimateBadge()
    {
        StrokeThickness = 0;
        Padding = new Thickness(4, 0);
        Margin = new Thickness(4, 0, 0, 0);
        StrokeShape = new RoundRectangle { CornerRadius = 4 };
        BackgroundColor = Color.FromArgb("#FFEDD5");
        VerticalOptions = LayoutOptions.Center;
        HorizontalOptions = LayoutOptions.Start;
        Content = new Label
        {
            Text = MarkText,
            FontSize = 11,
            TextColor = Color.FromArgb("#C2410C"),
            VerticalOptions = LayoutOptions.Center
        };
    }
}
