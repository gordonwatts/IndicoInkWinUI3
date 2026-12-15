using IndicoInk.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace IndicoInk;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--folder-sync-worker"])
            return FolderSync.RunWorker();
        if (args is ["--folder-sync-watch"])
            return FolderWatch.RunWorker().GetAwaiter().GetResult();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
        return 0;
    }
}
