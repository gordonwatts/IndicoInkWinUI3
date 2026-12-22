using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Pickers;

namespace IndicoInk;

public sealed partial class MainWindow
{
    // Some sites require an interactive browser check even for public PDFs.
    // Never transfer saved API keys or browser cookies between the two clients.
    private async Task VerifyPdf(Uri url, Stream output, CancellationToken ct)
    {
        var browser = new WebView2 { Height = 300, Width = 420 };
        var dialogError = Caption("");
        var dialog = new ContentDialog
        {
            XamlRoot = shell.XamlRoot,
            Title = "Browser verification · " + url.Host,
            Content = Column(Label("Complete the site check to open the slides. If the check stalls, open the link in your browser, save the PDF and select it here."),
                Btn("Open in browser", async () =>
                {
                    try { await Launch(url.AbsoluteUri); }
                    catch (Exception ex) { dialogError.Text = ex.Message; }
                }), dialogError, browser),
            PrimaryButtonText = "Choose saved PDF",
            CloseButtonText = "Cancel",
        };
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staging = Path.Combine(Db.Folder, Guid.NewGuid().ToString("N") + ".pdf");
        CoreWebView2DownloadOperation? active = null;
        await dialogs.WaitAsync(ct);
        try
        {
            var showing = dialog.ShowAsync().AsTask();
            using var registration = ct.Register(() => DispatcherQueue.TryEnqueue(dialog.Hide));
            try
            {
                var env = await CoreWebView2Environment.CreateWithOptionsAsync(null,
                    Path.Combine(Db.Folder, "VerificationBrowser"), null);
                var options = env.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled = true;
                await browser.EnsureCoreWebView2Async(env, options);
                var web = browser.CoreWebView2;
                web.NewWindowRequested += (_, e) => e.Handled = true;
                web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
                web.DownloadStarting += (_, e) =>
                {
                    var download = e.DownloadOperation;
                    if (active != null || showing.IsCompleted || download.Uri != url.AbsoluteUri
                        || download.TotalBytesToReceive > 500_000_000)
                    {
                        e.Cancel = true;
                        return;
                    }
                    e.Handled = true;
                    active = download;
                    e.ResultFilePath = staging;
                    download.BytesReceivedChanged += (_, _) =>
                    {
                        if (download.BytesReceived > 500_000_000) download.Cancel();
                    };
                    download.StateChanged += (_, _) =>
                    {
                        if (download.State == CoreWebView2DownloadState.Completed)
                            result.TrySetResult();
                        else if (download.State == CoreWebView2DownloadState.Interrupted)
                            dialogError.Text = "The transfer stopped. Choose a saved PDF or cancel and retry.";
                    };
                };
                web.NavigationStarting += (_, e) =>
                    e.Cancel = !Uri.TryCreate(e.Uri, UriKind.Absolute, out var target)
                        || target.Scheme != "https" || target.Authority != url.Authority;
                bool pdfNavigation = false;
                web.WebResourceResponseReceived += (_, e) =>
                {
                    if (e.Response.StatusCode == 200 && e.Request.Uri == url.AbsoluteUri
                        && e.Response.Headers.Contains("Content-Type")
                        && e.Response.Headers.GetHeader("Content-Type").StartsWith("application/pdf",
                            StringComparison.OrdinalIgnoreCase)) pdfNavigation = true;
                };
                web.NavigationCompleted += async (_, _) =>
                {
                    try
                    {
                        if (!pdfNavigation || web.Source != url.AbsoluteUri || active != null) return;
                        // GetContentAsync on the top-level PDF returns Edge's HTML viewer.
                        // Request a browser download of the same verified attachment instead.
                        await web.ExecuteScriptAsync(
                            "const link = document.createElement('a'); link.href = location.href; link.download = 'slides.pdf'; link.click();");
                    }
                    catch (Exception ex) { dialogError.Text = ex.Message; }
                };
                if (!showing.IsCompleted) web.Navigate(url.AbsoluteUri);
            }
            catch (Exception ex) { dialogError.Text = ex.Message; }
            if (await Task.WhenAny(showing, result.Task) == result.Task)
            {
                dialog.Hide();
                await showing;
                using var pdf = File.OpenRead(staging);
                await CopyPdf(pdf, output, ct);
                return;
            }
            if (await showing != ContentDialogResult.Primary) throw new OperationCanceledException();
            ct.ThrowIfCancellationRequested();
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".pdf");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, (nint)Hwnd);
            var file = await picker.PickSingleFileAsync() ?? throw new OperationCanceledException();
            using var saved = await file.OpenStreamForReadAsync();
            await CopyPdf(saved, output, ct);
        }
        finally
        {
            try
            {
                if (active?.State == CoreWebView2DownloadState.InProgress) active.Cancel();
                dialog.Hide();
                browser.Close();
                File.Delete(staging);
            }
            finally { dialogs.Release(); }
        }
    }

    private static async Task CopyPdf(Stream input, Stream output, CancellationToken ct)
    {
        byte[] buffer = new byte[65536];
        long total = 0;
        int n;
        while ((n = await input.ReadAsync(buffer, ct)) > 0)
        {
            total += n;
            if (total > 500_000_000) throw new InvalidDataException("Download exceeds the size limit.");
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
        }
    }
}
