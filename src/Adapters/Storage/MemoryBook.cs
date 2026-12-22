using InputAssistant.Core;

namespace InputAssistant.Adapters.Storage;

public sealed partial class MemoryBook(LocalStore store)
{
    private const string Kind = "memory";
    private readonly Dictionary<Guid,Row<Entry>> rows = [];
    private (MemoryContext Context, MemoryIndex Index)? index;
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
    public Task Clear() => Apply([], rows.Keys.ToArray());
    public Task Pause(Entry item, bool active) =>
        Apply([item with {State=active ? EntryState.Active : EntryState.Paused, Updated=DateTimeOffset.UtcNow}],[]);
    public Task Block(Entry item) => Apply([new Entry(item.Id,item.Kind,item.Scope,item.Kind == MemoryKind.Term &&
        item.Aliases.Length > 0 ? item.Aliases[0] : item.Key)
        { State=EntryState.Blocked, Source=Provenance.Manual }],[]);

    private async Task Apply(Entry[] put, Guid[] remove)
    {
        if (put.Length + remove.Length == 0) return;
        var changes = put.Select(item => new Change(Kind,item.Id,rows.GetValueOrDefault(item.Id)?.Revision ?? 0,item))
            .Concat(remove.Where(rows.ContainsKey).Select(id=>new Change(Kind,id,rows[id].Revision,null))).ToArray();
        await store.Write(changes);
        foreach (var change in changes)
        {
            if (change.Value is Entry item) rows[item.Id] = new(item.Id,change.Revision + 1,item);
            else rows.Remove(change.Id);
        }
        index = null;
        Revision++;
        Changed?.Invoke();
    }
}
