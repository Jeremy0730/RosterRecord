namespace RosterRecord.Services;

internal static class BackgroundKeepAlive
{
    public static IDisposable Acquire(int timeoutMs = 45_000)
    {
#if ANDROID
        try
        {
            var context = Android.App.Application.Context;
            if (context.GetSystemService(Android.Content.Context.PowerService) is not Android.OS.PowerManager powerManager)
                return Empty.Instance;

            var wakeLock = powerManager.NewWakeLock(Android.OS.WakeLockFlags.Partial, "RosterRecord:Reminder");
            if (wakeLock is null)
                return Empty.Instance;

            wakeLock.SetReferenceCounted(false);
            wakeLock.Acquire((long)timeoutMs);
            return new WakeLockScope(wakeLock);
        }
        catch
        {
            return Empty.Instance;
        }
#else
        return Empty.Instance;
#endif
    }

    private sealed class Empty : IDisposable
    {
        public static readonly Empty Instance = new();
        public void Dispose() { }
    }

#if ANDROID
    private sealed class WakeLockScope(Android.OS.PowerManager.WakeLock wakeLock) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                if (wakeLock.IsHeld)
                    wakeLock.Release();
            }
            catch
            {
                // Ignore release races if the timeout already dropped the lock.
            }
        }
    }
#endif
}
