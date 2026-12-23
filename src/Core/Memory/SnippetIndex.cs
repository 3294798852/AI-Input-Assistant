namespace InputAssistant.Core;

// Local, immutable view. Suggestions are never included in model hints.
public sealed class SnippetIndex
{
    public Entry[] Active { get; }
    public IReadOnlyDictionary<int,Entry> Shortcuts { get; }
    private readonly Dictionary<string,Entry[]> names;
    private readonly int[] lengths;

    public SnippetIndex(IEnumerable<Entry> all)
    {
        Active=all.Where(x=>x.Kind==MemoryKind.Snippet && x.State==EntryState.Active)
            .OrderByDescending(x=>x.Scope.Kind).ThenByDescending(x=>x.Updated).ToArray();
        Shortcuts=Active.Where(x=>x.ShortcutDigit!=null).GroupBy(x=>x.ShortcutDigit!.Value)
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        names=Active.Where(x=>x.SuggestInline).GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.OrdinalIgnoreCase);
        lengths=names.Keys.Select(x=>x.Length).Distinct().OrderDescending().ToArray();
    }

    public int Limit(MemoryContext context) => Active.Where(x=>x.SuggestInline && x.Scope.Applies(context))
        .Select(x=>x.Key.Length).DefaultIfEmpty().Max();

    public Entry[] Search(MemoryContext context,string query)
    {
        query=query.Trim();
        return Active.Where(x=>x.Scope.Applies(context) && x.Key.StartsWith(query,StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x=>x.Key.Length==query.Length).ToArray();
    }

    public Entry[] Match(MemoryContext context,string tail)
    {
        var lookup=names.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (int length in lengths)
        {
            if (length>tail.Length || !lookup.TryGetValue(tail.AsSpan(tail.Length-length),out var group)) continue;
            var hits=group.Where(x=>x.Scope.Applies(context)).ToArray();
            if (hits.Length>0) return hits;
        }
        return [];
    }
}
