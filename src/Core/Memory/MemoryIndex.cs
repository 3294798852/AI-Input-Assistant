namespace InputAssistant.Core;

public sealed class MemoryIndex
{
    private sealed class Node
    {
        public readonly Dictionary<char,Node> Children = [];
        public readonly List<Entry> Options = [];
    }
    private readonly Node root = new();
    private readonly List<Entry> hot = [];
    private readonly List<Entry> styles = [];
    public MemoryIndex(IEnumerable<Entry> source, MemoryContext context)
    {
        foreach (var entry in source)
        {
            if (entry.State != EntryState.Active || !entry.Scope.Applies(context)) continue;
            if (entry.Kind == MemoryKind.Snippet) continue;
            if (entry.Kind == MemoryKind.Style) { styles.Add(entry); continue; }
            if (entry.Kind == MemoryKind.Term && entry.SpeechHint && entry.Key.Length >= 3 &&
                entry.Exclude.Length == 0 && entry.Scope.Kind != ScopeKind.Global) hot.Add(entry);
            foreach (string name in entry.Aliases.Prepend(entry.Key).Where(x=>x.Length > 0).Distinct())
            {
                var node = root;
                foreach (char c in name)
                {
                    if (!node.Children.TryGetValue(c,out var next)) node.Children[c] = next = new();
                    node = next;
                }
                node.Options.Add(entry);
            }
        }
    }

    public string[] ForSpeech(Plan plan, Preferences prefs)
    {
        if (!prefs.ShareMemory || !plan.Model.AllowTerms || plan.Model.Protocol == Protocol.Zipformer ||
            plan.Model.Protocol == Protocol.CustomSpeech && plan.Model.Fields.Hints.Length == 0) return [];
        return hot.Where(e=>e.Receivers.Contains(plan.Connection.Id)).OrderBy(e=>e.Automatic)
            .ThenByDescending(e=>e.Scope.Kind).ThenByDescending(e=>e.Updated)
            .Select(e=>e.Key).Distinct().ToArray();
    }

    private static bool Word(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
    private static bool Boundary(string text, int start, int end) =>
        !(start > 0 && Word(text[start-1]) && Word(text[start])) &&
        !(end < text.Length && Word(text[end-1]) && Word(text[end]));
    private static bool Excluded(Entry item, string text, int at)
    {
        foreach (string exclusion in item.Exclude)
        {
            if (exclusion.Length == 0) continue;
            int left = Math.Max(0,at - exclusion.Length);
            int length = Math.Min(text.Length-left,at-left+exclusion.Length);
            if (text.AsSpan(left,length).Contains(exclusion.AsSpan(),StringComparison.Ordinal)) return true;
        }
        return false;
    }
    private static IEnumerable<MemoryHit> Ranked(IEnumerable<Entry> entries, int index, string word)
    {
        foreach (var group in entries.GroupBy(e=>e.Kind))
        {
            var selected = group.GroupBy(e=>(e.Automatic,e.Scope.Kind)).OrderBy(g=>g.Key.Automatic)
                .ThenByDescending(g=>g.Key.Kind).First().ToArray();
            bool conflict = selected.Select(e=>(e.Key,e.Value)).Distinct().Count() > 1;
            foreach (var e in selected) yield return new(e,index,word,conflict);
        }
    }

    public References Lookup(string text,string instruction="",ISet<Guid>? ignored=null)
    {
        var hits = new List<MemoryHit>();
        bool Include(Entry e) => ignored?.Contains(e.Id) != true;
        for (int i = 0; i < text.Length; ++i)
        {
            Node node = root;
            Entry[] best = [];
            int last = i;
            for (int j=i; j<text.Length && node.Children.TryGetValue(text[j],out var child);++j)
            {
                node = child;
                if (node.Options.Count == 0 || !Boundary(text,i,j+1)) continue;
                var available = node.Options.Where(e => Include(e) && !Excluded(e,text,i)).ToArray();
                if (available.Length == 0) continue;
                best = available;
                last = j+1;
            }
            if (last <= i) continue;
            var term = text[i..last];
            if (!ExplicitOverride(instruction,term)) hits.AddRange(Ranked(best,i,term));
            i = last-1;
        }
        foreach (var group in styles.Where(Include).Where(x =>
            text.Contains(x.Key,StringComparison.Ordinal) || instruction.Contains(x.Key,StringComparison.Ordinal)).GroupBy(x=>x.Key))
        {
            if (new[]{"一段","不要分点","不列","不用列表","改成段落","分点","列表","逐字","保持原样"}
                .Any(h=>instruction.Contains(h,StringComparison.Ordinal))) continue;
            hits.AddRange(Ranked(group,-1,group.Key));
        }
        return new(hits.ToArray());
    }
    private static bool ExplicitOverride(string instruction,string token)
    {
        return instruction.Contains(token,StringComparison.Ordinal) &&
            new[]{"展开","改成","改为","换成","替换","保留原样","不要改","全称","删除","去掉"}
                .Any(x=>instruction.Contains(x,StringComparison.Ordinal));
    }
}
