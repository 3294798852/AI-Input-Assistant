namespace InputAssistant.Core;

public enum MemoryKind { Term, Style, Fact, Snippet }
public enum ScopeKind { Global, Application, Project }
public enum EntryState { Active, Paused, Observing, Review, Blocked }
public enum Provenance { Manual, Automatic, Adopted }
public enum FeedbackSource { Typed, Spoken, Correction, Format, External, Rejected }

public sealed record MemoryContext(string Project, string App)
{
    public MemoryScope Narrowest => Project.Length != 0 ? new(ScopeKind.Project,Project)
        : App.Length > 0 ? new(ScopeKind.Application,App) : new(ScopeKind.Global,"");
}

public sealed record MemoryScope(ScopeKind Kind,string Name)
{
    public bool Applies(MemoryContext context) => Kind switch
    {
        ScopeKind.Project => Name == context.Project && Name.Length > 0,
        ScopeKind.Application => string.Equals(Name,context.App,StringComparison.OrdinalIgnoreCase) && Name.Length > 0,
        _ => true
    };
    public string Label => Kind switch
    {
        ScopeKind.Application => "应用 · "+Name, ScopeKind.Project => "项目 · "+Name, _ => "通用"
    };
}

public sealed record Proof(Guid Session, DateTimeOffset At, FeedbackSource Source, bool Supports,
    string Observation);

public sealed record Entry(Guid Id, MemoryKind Kind, MemoryScope Scope, string Key)
{
    // For terms the key is the canonical spelling. Only explicitly listed aliases may suggest a replacement.
    public string Value { get; init; } = "";
    public string[] Aliases { get; init; } = [];
    public string[] Exclude { get; init; } = [];
    public string Example { get; init; } = "";
    public bool SpeechHint { get; init; }
    public int? ShortcutDigit { get; init; }
    public bool SuggestInline { get; init; } = true;
    public Guid[] Receivers { get; init; } = [];
    public EntryState State { get; init; } = EntryState.Active;
    public Provenance Source { get; init; } = Provenance.Manual;
    public DateTimeOffset Updated { get; init; } = DateTimeOffset.UtcNow;
    public Proof[] Evidence { get; init; } = [];
    public bool Automatic => Source == Provenance.Automatic;
    public string TypeName => Kind switch { MemoryKind.Term=>"术语", MemoryKind.Style=>"习惯",
        MemoryKind.Fact=>"关系", _=>"常用语" };
    public string Status => State switch { EntryState.Active=>"生效", EntryState.Paused=>"暂停", EntryState.Observing=>"观察",
        EntryState.Review=>"待复核", _=>"不再学" };
    public string Origin => Source switch { Provenance.Manual=>"手工", Provenance.Adopted=>"手工接管", _=>"自动" };

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Key) || Key.Contains('\0')) throw new AssistantException("请填写名称或触发词。");
        if (Scope.Kind != ScopeKind.Global && string.IsNullOrWhiteSpace(Scope.Name))
            throw new AssistantException("请先选定项目或应用。");
        if (Kind != MemoryKind.Term && string.IsNullOrWhiteSpace(Value))
            throw new AssistantException("请填写这条记忆的内容。");
        if (Kind == MemoryKind.Snippet && (ShortcutDigit is < 0 or > 9 || Value.Contains('\0')))
            throw new AssistantException("请检查常用语正文和专属数字键。");
        if (Kind == MemoryKind.Term && Aliases.Contains(Key))
            throw new AssistantException("正确写法无需重复列为别名。");
    }
}

public sealed record MemoryHit(Entry Item,int Offset,string Match,bool Conflict = false)
{
    public bool Alternative => !Conflict && Offset>=0 && Item.Kind == MemoryKind.Term && Item.Key != Match;
    public bool CanShare(Plan plan, Preferences prefs) =>
        !Conflict && prefs.ShareMemory && Item.Receivers.Contains(plan.Connection.Id) &&
        (Item.Kind == MemoryKind.Term ? plan.Model.AllowTerms : plan.Model.AllowContext);
    public Hint AsHint() => Item.Kind switch {
        MemoryKind.Term => new("term",Match,Item.Key),
        MemoryKind.Style => new("style",Item.Key,Item.Value),
        _ => new("fact",Item.Key,Item.Value)
    };
}

public sealed record References(MemoryHit[] Hits)
{
    public Hint[] ForEditor(Plan plan, Preferences prefs) =>
        Hits.Where(x=>x.CanShare(plan,prefs)).Select(x=>x.AsHint()).Distinct().ToArray();

    public string[] CheckTerms(string result)
    {
        var warnings = new List<string>();
        foreach (var hit in Hits.DistinctBy(h=>h.Item.Id))
        {
            if (hit.Item.Kind != MemoryKind.Term || hit.Conflict) continue;
            if (!result.Contains(hit.Item.Key, StringComparison.Ordinal))
                warnings.Add($"请核对术语“{hit.Item.Key}” · {hit.Item.Scope.Label}");
        }
        return warnings.ToArray();
    }
}
