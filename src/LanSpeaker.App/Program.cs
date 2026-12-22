using LanSpeaker.App.Audio;
using LanSpeaker.App.Tray;
using LanSpeaker.Core;

namespace LanSpeaker.App;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\LanSpeaker_SingleInstance";

    [STAThread]
    private static void Main()
    {
        using var singleInstance = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            return;
        }

        try
        {
            // Prevent Windows 11 from ignoring timeBeginPeriod(1) and throttling this windowless tray app.
            WindowsTimerPrecision.DisableBackgroundTimerThrottling();

            ApplicationConfiguration.Initialize();

            var configStore = new AppConfigStore();
            using var controller = new AudioStreamController(configStore);
            using var trayContext = new TrayApplicationContext(controller);

            Application.Run(trayContext);
        }
        finally
        {
            singleInstance.ReleaseMutex();
        }
    }
}
