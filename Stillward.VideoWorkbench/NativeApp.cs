using Microsoft.UI.Xaml;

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
                string? samplePath = Environment.GetEnvironmentVariable("VIDEOWORKBENCH_NAV_SAMPLE");
                await window.RunNavigationCheckAsync(samplePath != null && File.Exists(samplePath) ? samplePath : null);
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "navigation-check.log"), "PASS: 3 cycles through every tool and Settings" + (samplePath != null ? " with media" : ""));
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
