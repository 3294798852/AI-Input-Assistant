using InputAssistant.Core;

namespace InputAssistant.Adapters.Storage;

public sealed partial class MemoryBook(LocalStore store)
{
    private const string Kind = "memory";
    private readonly Dictionary<Guid,Row<Entry>> rows = [];
    private (MemoryContext Context, MemoryIndex Index)? index;
    private SnippetIndex? snippets;
    public SnippetIndex Snippets => snippets ??= new(All);
    public bool Current(Entry entry) => ReferenceEquals(rows.GetValueOrDefault(entry.Id)?.Value,entry);
    public IEnumerable<Entry> All => rows.Values.Select(x=>x.Value);
    public long Revision { get; private set; }
    public event Action? Changed;
    public async Task Load()
    {
        var items = await store.Read<Entry>(Kind);
        foreach (var row in items) rows.Add(row.Id,row);
        Revision++;
    }

    public MemoryIndex Index(MemoryContext context)
    {
        if (index == null || index.Value.Context != context) index = (context,new MemoryIndex(All,context));
        return index.Value.Index;
    }

    public async Task Save(Entry entry)
    {
        if (entry.Kind==MemoryKind.Snippet)
            entry=entry with { Key=entry.Key.Trim(), Receivers=[], SpeechHint=false };
        entry.Validate();
        var old = rows.GetValueOrDefault(entry.Id)?.Value;
        var saved = entry with
        {
            Source = old?.Source is Provenance.Automatic or Provenance.Adopted ? Provenance.Adopted : Provenance.Manual,
            Evidence = [], Updated = DateTimeOffset.UtcNow,
            State = entry.State == EntryState.Paused ? EntryState.Paused : EntryState.Active
        };
        await Apply([saved],[]);
    }

    public Task Remove(Guid id) => Apply([], [id]);
    public Task Clear() => Apply([], All.Where(x=>x.Kind!=MemoryKind.Snippet).Select(x=>x.Id).ToArray());
    public Task Pause(Entry item, bool active) =>
        Apply([item with {State=active ? EntryState.Active : EntryState.Paused, Updated=DateTimeOffset.UtcNow}],[]);
    public Task Block(Entry item) => Apply([new Entry(item.Id,item.Kind,item.Scope,item.Kind == MemoryKind.Term &&
        item.Aliases.Length > 0 ? item.Aliases[0] : item.Key)
        { State=EntryState.Blocked, Source=Provenance.Manual }],[]);

    private async Task Apply(Entry[] put, Guid[] remove)
    {
        if (put.Length + remove.Length == 0) return;
        foreach (var item in put.Where(x=>x.Kind==MemoryKind.Snippet && x.State!=EntryState.Blocked))
        {
            foreach (var other in All.Where(x=>x.Kind==MemoryKind.Snippet && x.Id!=item.Id && x.State!=EntryState.Blocked))
            {
                if (other.Scope==item.Scope && string.Equals(other.Key,item.Key,StringComparison.OrdinalIgnoreCase))
                    throw new AssistantException("这个范围内已有同名常用语，请修改短名或编辑已有条目。");
                if (item.State==EntryState.Active && other.State==EntryState.Active &&
                    item.ShortcutDigit is int key && key==other.ShortcutDigit)
                    throw new AssistantException($"Ctrl+Alt+{key} 已绑定“{other.Key}”。");
            }
        }
        bool changed=put.Any(x=>x.Kind==MemoryKind.Snippet) ||
            put.Select(x=>x.Id).Concat(remove).Any(id=>rows.GetValueOrDefault(id)?.Value.Kind==MemoryKind.Snippet);
        var changes = put.Select(item => new Change(Kind,item.Id,rows.GetValueOrDefault(item.Id)?.Revision ?? 0,item))
            .Concat(remove.Where(rows.ContainsKey).Select(id=>new Change(Kind,id,rows[id].Revision,null))).ToArray();
        await store.Write(changes);
        foreach (var change in changes)
        {
            if (change.Value is Entry item) rows[item.Id] = new(item.Id,change.Revision + 1,item);
            else rows.Remove(change.Id);
        }
        index = null;
        if (changed) snippets=null;
        Revision++;
        Changed?.Invoke();
    }
}
