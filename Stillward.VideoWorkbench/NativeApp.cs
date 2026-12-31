using System.Runtime.Versioning;
using Microsoft.UI.Xaml;

[assembly: SupportedOSPlatform("windows10.0.19041.0")]

namespace Stillward.VideoWorkbench;

public sealed partial class NativeApp : Application
{
    private StudioWindow? window;

    public NativeApp()
    {
        UnhandledException += (_, e) =>
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "startup-error.log"), e.Exception.ToString());
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new StudioWindow();
        window.Activate();
        if (Environment.GetCommandLineArgs().Contains("--navigation-check"))
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "navigation-check.log"), "RUNNING");
            try
            {
                string? envSample = Environment.GetEnvironmentVariable("VIDEOWORKBENCH_NAV_SAMPLE");
                string? resolvedSample = envSample != null && File.Exists(envSample) ? envSample : null;
                await window.RunNavigationCheckAsync(resolvedSample);
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "navigation-check.log"), "PASS: 3 cycles through every tool and Settings" + (resolvedSample != null ? " with media" : ""));
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "navigation-check.log"), ex.ToString());
            }
            finally
            {
                window.Close();
            }
        }
    }
}
