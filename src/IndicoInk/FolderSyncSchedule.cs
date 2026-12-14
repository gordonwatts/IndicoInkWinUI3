using IndicoInk.Core;
using System.Collections.Concurrent;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer syncTimer = new();
    private readonly DispatcherTimer safetyScan = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly ConcurrentDictionary<Guid, byte> knownSyncFiles = new();
    private CancellationTokenSource? folderWatch;
    private SyncConnection? syncConnection;
    private Task? syncDatabaseWork;
    private bool syncStarted, scanRequested, syncRequested, waitingToApply;
    private readonly Microsoft.UI.Xaml.Controls.TextBlock deferredNotice =
        Label("Shared changes are waiting. Leave the reader to apply them.", 13);
    private Action? refreshSyncedPage;

    private void UpdateDeferredNotice() =>
        deferredNotice.Visibility = viewer != null && (discoveredSyncFiles.Length > 0 || waitingToApply)
            ? Visibility.Visible : Visibility.Collapsed;

    private bool SyncEnabled => !syncClosing && syncConnection is { Paused: false };
    private bool CanApplySync => viewer == null && running == null && refreshing == null;

    private void StartFolderSync()
    {
        if (syncStarted)
            return;
        syncStarted = true;
        syncTimer.Tick += (_, _) =>
        {
            syncTimer.Stop();
            _ = SyncFolder();
        };
        safetyScan.Tick += (_, _) => RequestFolderScan();
        Db.SyncEditsQueued += ScheduleFolderSync;
        ConfigureFolderSync();
    }

    private void StopFolderSync()
    {
        syncClosing = true;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Db.SyncEditsQueued -= ScheduleFolderSync;
        safetyScan.Stop();
        syncTimer.Stop();
        var watch = folderWatch;
        folderWatch = null;
        watch?.Cancel();
        syncAttempt?.Cancel();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Resume)
            DispatcherQueue.TryEnqueue(CheckFolderNow);
    }

    private void ConfigureFolderSync()
    {
        folderWatch?.Cancel();
        folderWatch = null;
        syncAttempt?.Cancel();
        safetyScan.Stop();
        syncTimer.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        syncConnection = Db.SyncConnection;
        discoveredSyncFiles = [];
        knownSyncFiles.Clear();
        lastReadSyncFile = null;
        waitingToApply = false;
        UpdateDeferredNotice();
        if (!SyncEnabled)
            return;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        safetyScan.Start();
        var watch = new CancellationTokenSource();
        folderWatch = watch;
        _ = WatchFolder(syncConnection!.Folder, watch);
        CheckFolderNow();
    }

    private async Task WatchFolder(string folder, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        var notices = new Dictionary<Guid, SyncFile>();
        bool fullCheck = false, dispatched = false;
        void Changed(SyncFile? file)
        {
            if (file != null && knownSyncFiles.ContainsKey(file.Id))
                return;
            lock (notices)
            {
                if (file == null || notices.Count == 2048)
                    fullCheck = true;
                else
                    notices[file.Id] = file;
                if (dispatched)
                    return;
                dispatched = true;
            }
            DispatcherQueue.TryEnqueue(() =>
            {
                SyncFile[] files;
                bool scan;
                lock (notices)
                {
                    files = [.. notices.Values];
                    notices.Clear();
                    scan = fullCheck;
                    fullCheck = dispatched = false;
                }
                if (folderWatch != lifetime)
                    return;
                var seen = discoveredSyncFiles.Select(f => f.Id).ToHashSet();
                discoveredSyncFiles = [.. discoveredSyncFiles,
                    .. files.Where(f => !knownSyncFiles.ContainsKey(f.Id) && seen.Add(f.Id))];
                UpdateDeferredNotice();
                if (scan)
                    RequestFolderScan();
                else
                    ScheduleDeferredImport();
            });
        }

        try
        {
            while (true)
            {
                try
                {
                    await Task.Run(() => FolderWatch.Run(Environment.ProcessPath!, folder, Changed, token), token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException
                    or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
                {
                    token.ThrowIfCancellationRequested();
                    RequestFolderScan();
                }
                // A restart timer is needed only while the watcher is unavailable.
                await Task.Delay(TimeSpan.FromMinutes(1), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { lifetime.Dispose(); }
    }

    private void CheckFolderNow()
    {
        if (!SyncEnabled)
            return;
        syncTimer.Stop();
        retryFolderAfter = default;
        RequestFolderScan();
    }

    private void RequestFolderScan()
    {
        scanRequested = true;
        ScheduleFolderSync();
    }

    private void ScheduleDeferredImport()
    {
        UpdateDeferredNotice();
        if (CanApplySync && (discoveredSyncFiles.Length != 0 || waitingToApply))
            ScheduleFolderSync();
    }

    private void ScheduleFolderSync()
    {
        if (!SyncEnabled)
            return;
        syncRequested = true;
        if (syncAttempt != null || syncTimer.IsEnabled)
            return;
        var wait = retryFolderAfter - DateTimeOffset.UtcNow;
        syncTimer.Interval = wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(400);
        syncTimer.Start();
    }

    private async Task<T> OnSyncDatabase<T>(Func<Library, T> operation, CancellationToken ct)
    {
        var folder = Db.Folder;
        await WaitForSyncDatabase(ct);
        var work = Task.Run(() =>
        {
            using var database = new Library(folder, initialize: false);
            return operation(database);
        }, ct);
        syncDatabaseWork = work;
        try { return await work; }
        finally
        {
            if (syncDatabaseWork == work)
                syncDatabaseWork = null;
        }
    }

    private async Task WaitForSyncDatabase(CancellationToken ct)
    {
        while (syncDatabaseWork is { IsCompleted: false } work)
        {
            try { await work.WaitAsync(ct); }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // The sync attempt reports its error. Local operations can proceed.
            }
        }
        ct.ThrowIfCancellationRequested();
    }
}
