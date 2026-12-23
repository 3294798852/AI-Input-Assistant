using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal partial class DraftWindow
{
    private readonly HashSet<Guid> ignore = [];
    private HashSet<Guid> sent = [];
    private readonly DispatcherTimer referencesTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private bool usingPrivate;
    private Guid? voiceRecipient;
    private Guid? boundTo;
    private bool requiresReview;
    internal event Action<string,string>? MemoryRequested;

    private void InitReferences()
    {
        boundTo=services.Options.Models.FirstOrDefault(x=>x.Id==services.Options.Editor)?.ConnectionId;
        services.Book.Changed += RefreshMemory;
        referencesTimer.Tick += (_,_)=>RefreshCount();
        Body.TextChanged += (_,_)=>Schedule();
        Instruction.TextChanged += (_,_)=>Schedule();
        RefreshCount();
    }
    private void CloseReferences()
    {
        referencesTimer.Stop();
        services.Book.Changed -= RefreshMemory;
    }
    private void Schedule()
    {
        referencesTimer.Stop();
        referencesTimer.Start();
    }
    private void RefreshMemory()
    {
        generation?.Cancel();
        if (sent.Count>0 || usingPrivate)
        {
            requiresReview=true;
            usingPrivate = true;
            sent.Clear();
            Status.Text = "参考条目或范围已变化，请重新核对当前稿。";
        }
        RefreshCount();
    }
    private References ResolveReferences(string instruction)
        => services.Book.Index(services.Options.Context(target.App)).Lookup(Body.Text,instruction,ignore);

    private void RefreshCount()
    {
        referencesTimer.Stop();
        var project = services.Options.Context(target.App).Project;
        Book.Content = project == "" ? "我的记忆" : "记忆 · " + project;
        Book.ToolTip = Book.Content;
        var result = ResolveReferences(Instruction.Text);
        int count = result.Hits.Select(h=>h.Item.Id).Union(sent).Count();
        var suggestion = result.Hits.FirstOrDefault(x=>x.Alternative);
        ReferencesButton.Content = suggestion!=null && suggestion.Item.Key.Length<=8 ? "建议 · "+suggestion.Item.Key : $"参考 {count}";
        ReferencesButton.Visibility = count > 0 || ignore.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReferencesButton.ToolTip = "查看本次候选与已附加的记忆";
    }

    private void Manage(object sender,RoutedEventArgs e) => MemoryRequested?.Invoke(target.App,"");
    private void Remember(object sender,RoutedEventArgs e) => MemoryRequested?.Invoke(target.App,Body.SelectedText);

    internal void InsertSnippet(string text)
    {
        if (Busy) return;
        usingPrivate = true;
        int start = Body.SelectionStart;
        MarkNext(Authorship.Memory);
        Body.SelectedText = text;
        Body.Select(Math.Min(Body.Text.Length,start+text.Length),0);
        Body.Focus();
    }

    private bool ConfirmReceiver(Plan plan,EditRequest request)
    {
        bool changed = boundTo != null && boundTo != plan.Connection.Id;
        if (plan.Model.Protocol.Managed()) { boundTo = plan.Connection.Id; return true; }
        if (!changed && !usingPrivate && (!oral || voiceRecipient == plan.Connection.Id))
        { boundTo=plan.Connection.Id; return true; }
        var text = request.Source.Length > 200 ? request.Source[..200]+"…" : request.Source;
        string reason = changed ? "稿件将交给新的文字服务。" : usingPrivate ? "正文中使用过本机记忆。" : "语音转写稿将交给文字服务。";
        if (MessageBox.Show(this,$"{reason}\n接收方  {plan.Endpoint}\n\n{text}\n\n确认提交当前整段正文及改稿要求？",
            "核对本次外发",MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return false;
        boundTo=voiceRecipient=plan.Connection.Id;
        return true;
    }

    private void OpenReferences(object sender,RoutedEventArgs e)
    {
        var menu = new ContextMenu {PlacementTarget=ReferencesButton};
        var refs = ResolveReferences(Instruction.Text);
        var groups = refs.Hits.GroupBy(h=>h.Item.Id).ToArray();
        foreach (var group in groups)
        {
            var hit = group.First();
            var item = hit.Item;
            string detail = item.Kind==MemoryKind.Term ? item.Key : item.Key+" · "+item.Value;
            string used = sent.Contains(item.Id) ? "已附加" : hit.Conflict ? "写法冲突" : "本机命中";
            var top = new MenuItem { Header=detail+"    "+used,ToolTip=item.Example };
            top.Items.Add(new MenuItem { Header=item.Scope.Label+"  ·  "+item.Origin+"  ·  "+item.TypeName,IsEnabled=false });
            foreach (var option in group.Where(x=>x.Item.Kind==MemoryKind.Term && x.Match!=x.Item.Key))
            {
                var apply = new MenuItem { Header=$"第 {option.Offset+1} 字   {option.Match} → {item.Key}",IsEnabled=!Busy };
                apply.Click+=(_,_) =>
                {
                    if (Busy || !Body.Text.AsSpan(option.Offset).StartsWith(option.Match, StringComparison.Ordinal)) return;
                    Body.Select(option.Offset,option.Match.Length);
                    InsertSnippet(item.Key);
                };
                top.Items.Add(apply);
            }
            if (!hit.Conflict && LocalEdits.AsList(Body.Text,item) is string formatted)
            {
                var apply = new MenuItem { Header="在本机套用列表排版", IsEnabled=!Busy };
                apply.Click+=(_,_)=> { Body.SelectAll(); InsertSnippet(formatted); };
                top.Items.Add(apply);
            }
            var hide = new MenuItem {Header="本次不参考"};
            hide.Click+=(_,_)=> { ignore.Add(item.Id); RefreshMemory(); Status.Text="本次后续生成将跳过此条。"; };
            top.Items.Add(hide);
            menu.Items.Add(top);
        }
        foreach (var entry in services.Book.All.Where(x=>sent.Contains(x.Id)&&groups.All(g=>g.Key!=x.Id)))
        {
            var b = new MenuItem {Header=$"{entry.Key}    已附加 · 本次移除"};
            b.Click+=(_,_)=>{ignore.Add(entry.Id); RefreshMemory(); };
            menu.Items.Add(b);
        }
        if (ignore.Count>0)
        {
            var all = new MenuItem {Header="恢复本次已移除条目"};
            all.Click+=(_,_)=>{ignore.Clear();RefreshCount();};
            menu.Items.Add(all);
        }
        if (menu.Items.Count==0) menu.Items.Add(new MenuItem {Header="当前正文没有命中记忆",IsEnabled=false});
        menu.Items.Add(new Separator());
        var add = new MenuItem{Header=Body.SelectionLength==0 ? "管理记忆" : "记住选中文字"};
        add.Click+=Remember;
        menu.Items.Add(add);
        menu.IsOpen=true;
    }
}
