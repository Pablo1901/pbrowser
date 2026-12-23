using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace PBrowser;

public static class Program
{
    [STAThread]
    private static void Main()
    {
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(startup =>
            {
                try
                {
                    var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    _ = new App();
                }
                catch (Exception ex)
                {
                    CrashReporter.Report("Application.Start", ex);
                    throw;
                }
            });
        }
        catch (Exception ex)
        {
            CrashReporter.Report("Main", ex, showDialog: true);
            throw;
        }
    }
}
