using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace RosterRecord;

[Activity(
    Theme = "@style/Roster.SplashTheme",
    MainLauncher = true,
    NoHistory = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class SplashActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        var image = new ImageView(this);
        image.SetScaleType(ImageView.ScaleType.FitXy);
        image.SetImageResource(Resource.Drawable.splash);
        image.SetAdjustViewBounds(false);
        image.LayoutParameters = new ViewGroup.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent);
        SetContentView(image);

        image.Post(() =>
        {
            var intent = new Intent(this, typeof(MainActivity));
            intent.AddFlags(ActivityFlags.NoAnimation);
            StartActivity(intent);
            if (OperatingSystem.IsAndroidVersionAtLeast(34))
                OverrideActivityTransition(OverrideTransition.Open, 0, 0);
            else
            {
#pragma warning disable CA1422
                OverridePendingTransition(0, 0);
#pragma warning restore CA1422
            }
            Finish();
        });
    }
}
