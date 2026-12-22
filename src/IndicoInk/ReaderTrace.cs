using System.Diagnostics.Tracing;

namespace IndicoInk;

// Opt-in EventPipe events. Never include slide titles, pen coordinates or note text.
[EventSource(Name = "IndicoInk-Reader")]
internal sealed class ReaderTrace : EventSource
{
    internal static readonly ReaderTrace Log = new();

    [Event(1)]
    public void Contact(long book, long page) => WriteEvent(1, book, page);

    [Event(2)]
    public void PenUp(long book, long samples) => WriteEvent(2, book, samples);

    [Event(3)]
    public void Drawn(long book, long page) => WriteEvent(3, book, page);

    [Event(4)]
    public void Saving(long book, long page) => WriteEvent(4, book, page);

    [Event(5)]
    public void Saved(long book, long page) => WriteEvent(5, book, page);
}
