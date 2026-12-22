namespace InputAssistant.Core;

public sealed record Update(Entry[] Put, Guid[] Remove);

public static class Learning
{
    private static string Trigger(Entry entry) =>
        entry.Kind==MemoryKind.Term && entry.Aliases.Length>0 ? entry.Aliases[0] : entry.Key;
    private static string Target(Entry entry) => entry.Kind==MemoryKind.Term ? entry.Key : entry.Value;

    public static Update Propose(IEnumerable<Entry> entries,Observation[] observations,Guid session,DateTimeOffset now)
    {
        Dictionary<Guid,Entry> changes=[];
        var all = entries.ToList();
        foreach (var item in observations)
        {
            var scope = all.Where(x=>x.Scope==item.Scope && x.Kind==item.Kind).ToArray();
            if (scope.Any(x=>!x.Automatic &&
                (x.Key==item.Trigger || x.Key==item.Value || x.Aliases.Contains(item.Trigger)))) continue;
            var group = scope.Where(x=>x.Automatic && Trigger(x)==item.Trigger).ToList();
            if (item.Kind==MemoryKind.Term)
            {
                var reverse = scope.FirstOrDefault(x=>x.Automatic && Trigger(x)==item.Value && Target(x)==item.Trigger);
                if (reverse!=null)
                {
                    Add(reverse,false,"用户恢复原写法");
                    continue;
                }
            }
            if (group.All(x=>Target(x)!=item.Value) && item.Positive)
            {
                bool term = item.Kind==MemoryKind.Term;
                var entry = new Entry(Guid.NewGuid(), item.Kind, item.Scope, term ? item.Value : item.Trigger)
                {
                    Source=Provenance.Automatic, State=EntryState.Observing,
                    Aliases=term ? [item.Trigger] : [],
                    Value=term ? "" : item.Value,
                    Updated=now
                };
                group.Add(entry);
                all.Add(entry);
            }
            foreach (var entry in group)
            {
                bool support=Target(entry)==item.Value && item.Positive;
                string proof = item.Kind switch
                {
                    MemoryKind.Term => support ? "亲自纠正　"+item.Trigger+" → "+item.Value : "出现其他写法",
                    MemoryKind.Style => support ? item.Trigger+"　手动改为列表" : item.Trigger+"　改回段落",
                    _ => support ? (item.Source==FeedbackSource.Typed ? "本人键入明确关系" : "本人明确口述关系") : "出现相反说明"
                };
                Add(entry,support,proof);
            }

            void Add(Entry previous,bool support,string note)
            {
                var entry = changes.GetValueOrDefault(previous.Id,previous);
                if (entry.State is EntryState.Blocked or EntryState.Paused) return;
                var seen=entry.Evidence.FirstOrDefault(x=>x.Session==session);
                if (seen!=null && seen.Supports==support) return;
                var evidence = entry.Evidence.Where(x=>x.Session!=session).Append(
                    new Proof(session,now,item.Source,support,note)).ToArray();
                // The threshold uses five choices. Retain prior votes for undo within a live session.
                var changed = entry with {Evidence=evidence, Updated=now};
                var state = Score(changed);
                if (group.Count>1 && item.Kind is MemoryKind.Term or MemoryKind.Fact) state=EntryState.Review;
                changes[changed.Id] = changed with {State=state};
            }
        }
        return new(changes.Values.ToArray(),[]);
    }

    private static EntryState Score(Entry e)
    {
        if (e.State==EntryState.Paused) return e.State;
        if (e.Kind == MemoryKind.Style)
        {
            var recent=e.Evidence.TakeLast(5).ToArray();
            int support=recent.Count(x=>x.Supports);
            if (support>=3 && support*5>=recent.Length*4) return EntryState.Active;
            return e.Evidence.Any(x=>!x.Supports) ? EntryState.Review : EntryState.Observing;
        }
        if (e.Evidence.Any(x=>!x.Supports)) return EntryState.Review;
        return e.Evidence.Length>=2 ? EntryState.Active : EntryState.Observing;
    }

    public static Update Undo(IEnumerable<Entry> entries,Guid session)
    {
        var put=new List<Entry>();
        List<Guid> remove=[];
        foreach (var entry in entries.Where(e=>e.Automatic && e.Evidence.Any(p=>p.Session==session)))
        {
            var kept = entry.Evidence.Where(x=>x.Session!=session).ToArray();
            if (kept.Length==0) { remove.Add(entry.Id); continue; }
            var changed = entry with { Evidence=kept, Updated=kept[^1].At };
            put.Add(changed with {State=Score(changed)});
        }
        return new(put.ToArray(), remove.ToArray());
    }

    public static Update Expire(IEnumerable<Entry> entries, DateTimeOffset now)
    {
        List<Entry> put=[];
        List<Guid> remove=[];
        foreach (var e in entries.Where(e=>e.Automatic))
        {
            if (e.State==EntryState.Observing)
            {
                var evidence=e.Evidence.Where(p=>now-p.At<=TimeSpan.FromDays(30)).ToArray();
                if (evidence.Length==0) remove.Add(e.Id);
                else if (evidence.Length<e.Evidence.Length) put.Add(e with {Evidence=evidence});
            }
            else if (e.State==EntryState.Active && e.Evidence.Where(x=>x.Supports).All(x=>now-x.At>TimeSpan.FromDays(90)))
                put.Add(e with {State=EntryState.Review});
        }
        return new(put.ToArray(),remove.ToArray());
    }
}
