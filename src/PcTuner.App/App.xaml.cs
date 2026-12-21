using System.Windows;
using PcTuner.Core;

namespace PcTuner.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Log.Start("dashboard");

        // A fault while drawing one update should cost that update, not the window. It is logged, and the
        // next sample gets a fresh attempt. Faults outside the UI thread are logged before the process ends.
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("unhandled error on the UI thread; continuing", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("unhandled exception, dashboard is exiting", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("unobserved task exception", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);
    }
}
