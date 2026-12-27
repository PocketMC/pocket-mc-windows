using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PocketMC.Desktop.Tests.TestSupport.Utilities;

/// <summary>Own the process-wide WPF Application on one live STA dispatcher.</summary>
internal static class SharedWpfStaHost
{
    private static readonly Lazy<Task<Dispatcher>> DispatcherLazy = new(CreateStaDispatcher);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static Task<Dispatcher> CreateStaDispatcher()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

                var app = System.Windows.Application.Current ??
                    new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                // Never silently adopt an Application owned by a short-lived or foreign thread.
                app.VerifyAccess();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var resources = app.Resources;
                if (!resources.Contains("BoolToVis"))
                {
                    resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
                    resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
                    resources["BoolToVis"] = new BooleanToVisibilityConverter();
                }

                ready.TrySetResult(dispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                ready.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "PocketMC desktop test STA"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    public static async Task RunAsync(Func<Task> action)
    {
        // Multiple xUnit classes use the same dispatcher and shared resources. Do not
        // interleave their async UI actions while an earlier action is awaiting.
        if (!await Gate.WaitAsync(TimeSpan.FromMinutes(3)))
            throw new TimeoutException("Timed out waiting for the shared WPF test host.");
        try
        {
            var dispatcher = await DispatcherLazy.Value.WaitAsync(TimeSpan.FromSeconds(30));
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await action();
                    completion.TrySetResult();
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }));
            await completion.Task.WaitAsync(TimeSpan.FromMinutes(2));
        }
        finally
        {
            Gate.Release();
        }
    }
}
