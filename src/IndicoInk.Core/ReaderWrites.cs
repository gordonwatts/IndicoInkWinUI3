namespace IndicoInk.Core;

// Owned by the reader's synchronization context. Only the operation passed to
// Task.Run touches the worker connection. Keep a failed operation at the head
// so its dependent edits can never overtake it, even across a manual retry.
public sealed class ReaderWrites(string folder, Action published, Action<Exception> failed)
{
    private readonly Queue<(Action<Library> Write, Action? Saved)> pending = new();
    private Task<bool> drain = Task.FromResult(true);

    public bool Pending { get { lock (pending) return pending.Count != 0; } }

    public void Enqueue(Action<Library> write, Action? saved = null)
    {
        lock (pending)
        {
            pending.Enqueue((write, saved));
            if (pending.Count == 1) drain = Drain();
        }
    }

    public Task<bool> Flush()
    {
        lock (pending)
        {
            if (pending.Count > 0 && drain.IsCompleted) drain = Drain();
            return drain;
        }
    }

    private async Task<bool> Drain()
    {
        // Defer even the first connection open until after drawing the stroke.
        await Task.Yield();
        while (true)
        {
            (Action<Library> Write, Action? Saved) item;
            lock (pending) item = pending.Peek();
            bool changed = false;
            try
            {
                await Task.Run(() =>
                {
                    using var db = new Library(folder, initialize: false);
                    db.SyncEditsQueued += () => changed = true;
                    db.WriteReaderEdit(item.Write);
                });
            }
            catch (Exception ex)
            {
                failed(ex);
                return false;
            }
            item.Saved?.Invoke();
            if (changed) published();
            lock (pending)
            {
                pending.Dequeue();
                if (pending.Count == 0) return true;
            }
        }
    }
}
