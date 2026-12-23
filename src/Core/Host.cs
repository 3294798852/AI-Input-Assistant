namespace InputAssistant.Core;

public enum Access { Unavailable, Forbidden, ReadOnly, Caret, Selection }

public sealed record Target(Guid Id, string App, Access Access, string Text = "", string Hint = "")
{
    public bool Writable => Access is Access.Caret or Access.Selection;
    public static Target NoTarget(string reason, Access access = Access.Unavailable) =>
        new(Guid.Empty, "", access, Hint: reason);
}

public interface ITargetAccess
{
    Task<Target> CaptureAsync();
    Task<bool> IsCurrentAsync(Target target);
}

public enum UserAction { Dictate, Edit, Cancel, Snippet, DirectSnippet, AcceptSnippet, Translate }

public sealed record InputSession(Guid Id,UserAction Action,Target Target,Preferences Options,long MemoryRevision)
{
    public MemoryContext Context => Options.Context(Target.App);
    public Feedback? Evidence(string source,string result,Authorship author,Requirement[] instructions) =>
        !Options.Learn || author==Authorship.Memory || Action==UserAction.Translate ? null :
            new(Id,Context,Action==UserAction.Edit ? source : result,result,source,author==Authorship.Model,
                [new(0,result.Length,author)],instructions,MemoryRevision);
}
