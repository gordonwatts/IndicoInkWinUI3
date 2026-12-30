namespace IndicoInk;

// Page numbers always refer to the original document, even when there are gaps.
internal readonly record struct SlideFilter(bool Enabled, IReadOnlySet<int> Marked)
{
    internal bool Includes(int page) => !Enabled || Marked.Contains(page);

    // Prefer the next marked page, falling back to the preceding one at the end.
    internal int? Select(int page) => Includes(page) ? page :
        Marked.Count == 0 ? null : Marked.Where(n => n > page).DefaultIfEmpty(Marked.Max()).Min();
}
