namespace InputAssistant.Core;

public enum Authorship { Unknown, Host, Keyboard, Voice, Paste, Model, Memory }
public readonly record struct Segment(int Start,int End,Authorship Author);

public sealed class Attribution
{
    private List<Segment> parts = [];
    public void Reset(int length, Authorship author) => parts = length==0 ? [] : [new(0,length,author)];

    // Piece boundaries follow TextChanged UTF-16 offsets. No copy of the document is needed.
    public void Replace(int start,int removed,int inserted,Authorship author)
    {
        if (start<0 || removed<0 || inserted<0) throw new ArgumentOutOfRangeException(nameof(start));
        var next = new List<Segment>(parts.Count+2);
        void Add(int begin,int end,Authorship source)
        {
            if (begin>=end) return;
            if (next.Count>0 && next[^1].End==begin && next[^1].Author==source)
                next[^1]=next[^1] with {End=end};
            else next.Add(new(begin,end,source));
        }
        foreach (var run in parts)
        {
            if (run.Start>=start) break;
            Add(run.Start,Math.Min(run.End,start),run.Author);
        }
        Add(start,start+inserted,author);
        int delta=inserted-removed;
        foreach (var run in parts)
        {
            if (run.End<=start+removed) continue;
            Add(Math.Max(run.Start,start+removed)+delta,run.End+delta,run.Author);
        }
        parts=next;
    }

    public Segment[] Capture() => parts.ToArray();
    public static bool Own(Segment[] marks,int from,int length, bool typedOnly=false)
    {
        int end=from+length;
        if (length<=0) return false;
        foreach (var mark in marks)
        {
            if (mark.End<=from) continue;
            if (mark.Start>from || mark.Author!=Authorship.Keyboard && (typedOnly || mark.Author!=Authorship.Voice)) return false;
            from = mark.End;
            if (from>=end) return true;
        }
        return false;
    }
}

public sealed record Feedback(Guid Session, MemoryContext Context, string Before, string After, string Original,
    bool Generated, Segment[] Marks, Requirement[] Requirements, long Epoch);
public sealed record Observation(MemoryKind Kind,MemoryScope Scope,string Trigger,string Value,
    FeedbackSource Source,bool Positive=true);
