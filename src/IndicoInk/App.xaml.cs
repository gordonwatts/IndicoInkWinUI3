using System.IO.Pipes;
using System.Security.Principal;
using IndicoInk.Core;
using Microsoft.UI.Xaml;

namespace IndicoInk;

public partial class App : Application
{
    private MainWindow? main;
    private Mutex? single;

    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var folder = Environment.GetEnvironmentVariable("INDICOINK_NATIVE_DATA")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "IndicoInk.Native"
            );
        var name =
            "IndicoInk.Native."
            + Links.Hash(WindowsIdentity.GetCurrent().User!.Value + Path.GetFullPath(folder))[..24];
        var url = Environment
            .GetCommandLineArgs()
            .Skip(1)
            .Select(s => s.StartsWith("--indico-url=") ? s[13..] : s)
            .FirstOrDefault(s => Links.Web(s) != null);
        single = new Mutex(true, "Local\\" + name, out var first);
        if (!first)
        {
            using var pipe = new NamedPipeClientStream(
                ".",
                name,
                PipeDirection.Out,
                PipeOptions.CurrentUserOnly
            );
            try
            {
                pipe.Connect(4000);
                using var writer = new StreamWriter(pipe);
                writer.WriteLine(url ?? "");
            }
            catch (IOException) { }
            catch (TimeoutException) { }
            Exit();
            return;
        }
        var library = await Task.Run(() => new Library(folder));
        main = new MainWindow(library, url);
        main.Activate();
        _ = Listen(name);
    }

    private async Task Listen(string name)
    {
        while (main != null)
        {
            using var pipe = new NamedPipeServerStream(
                name,
                PipeDirection.In,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
            );
            await pipe.WaitForConnectionAsync().ConfigureAwait(false);
            using var reader = new StreamReader(pipe);
            var url = await reader.ReadLineAsync().ConfigureAwait(false);
            main.DispatcherQueue.TryEnqueue(() =>
            {
                main.Activate();
                if (Links.Web(url) != null)
                    main.OpenAddress(url!);
            });
        }
    }
}
