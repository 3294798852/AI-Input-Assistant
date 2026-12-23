using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal partial class MemoryWindow : WorkspaceWindow
{
    private readonly Services services;
    private readonly string app;
    private readonly bool inserting;
    private readonly CancellationTokenSource closed = new();
    private Entry? current;
    private bool ready;
    internal string? Inserted { get; private set; }
    private MemoryContext Context => services.Options.Context(app);
    private static Visibility See(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
    private static string[] Split(string text) => text.Split(['、','，',',','\r','\n'],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();

    public MemoryWindow(Services services,string app,string seed="",bool inserting=false,string alias="",bool snippets=false)
    {
        this.services = services;
        this.app = app;
        this.inserting = inserting;
        InitializeComponent();
        Kind.ItemsSource = new[]{"术语","写作习惯","内容关系","常用语"};
        Filter.ItemsSource = new[]{"当前范围","所有项目","最近学到","已暂停或排除","常用语"};
        Shortcut.ItemsSource = new[]{"不设置"}.Concat(Enumerable.Range(0,10).Select(i=>$"Ctrl + Alt + {i}")).ToArray();
        Filter.SelectedIndex = snippets ? 4 : 0;
        Bind.Visibility = See(app.Length > 0);
        Bind.Content = "绑定 " + app;
        Bind.IsChecked = services.Options.AppProjects.ContainsKey(app.ToUpperInvariant());
        LoadProjects();
        ready = true;
        Reload();
        if (snippets && List.Items.Count>0) List.SelectedIndex=0;
        else Edit(NewEntry(seed) with {Aliases=alias=="" ? [] : [alias]});
        if (seed.Length > 0) Status.Text = "核对写法和范围，保存后生效。";
        Closed += (_,_) =>
        {
            closed.Cancel();
            if (Application.Current is App program) program.CancelDefinition();
            closed.Dispose();
        };
    }

    private void LoadProjects()
    {
        Project.ItemsSource = new[]{"通用"}.Concat(services.Options.Projects)
            .Concat(services.Book.All.Where(x=>x.Scope.Kind == ScopeKind.Project).Select(x=>x.Scope.Name))
            .Distinct().ToArray();
        Project.Text = Context.Project == "" ? "通用" : Context.Project;
        ProjectLabel.Text = "项目  ·  " + Project.Text;
    }

    private async void SetProject(object sender,RoutedEventArgs e)
    {
        var old = services.Options;
        string name = Project.Text.Trim();
        if (name == "通用") name = "";
        var bindings = new Dictionary<string,string>(old.AppProjects);
        if (app.Length > 0)
        {
            if (Bind.IsChecked == true && name.Length>0) bindings[app.ToUpperInvariant()] = name;
            else bindings.Remove(app.ToUpperInvariant());
        }
        var projects = name.Length == 0 ? old.Projects : old.Projects.Append(name).Distinct().ToArray();
        var next = old with { Project = Bind.IsChecked == true && app.Length>0 ? "" : name, Projects=projects, AppProjects=bindings };
        await Change(()=>services.Settings.Save(old,next),"已切换范围。",true);
        Bind.IsChecked = bindings.ContainsKey(app.ToUpperInvariant());
    }

    private void Reload()
    {
        var query = Query.Text.Trim();
        var entries = services.Book.All;
        entries = Filter.SelectedIndex switch
        {
            1 => entries,
            2 => entries.Where(x=>x.Automatic),
            3 => entries.Where(x=>x.State != EntryState.Active),
            4 => entries.Where(x=>x.Kind == MemoryKind.Snippet),
            _ => entries.Where(x=>x.Scope.Applies(Context))
        };
        List.ItemsSource = entries.Where(x => query.Length == 0 ||
            x.Aliases.Append(x.Key).Append(x.Value).Any(v=>v.Contains(query,StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x=>x.Updated).ToArray();
    }
    private Entry NewEntry(string seed="") => Filter.SelectedIndex==4
        ? new Entry(Guid.NewGuid(),MemoryKind.Snippet,new(ScopeKind.Global,""),seed)
        : new Entry(Guid.NewGuid(),MemoryKind.Term,Context.Narrowest,seed);

    private void FilterChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!ready) return;
        Reload();
        if (List.Items.Count>0) List.SelectedIndex=0;
        else Edit(NewEntry());
    }
    private void Search(object sender,TextChangedEventArgs e) { if (ready) Reload(); }
    private void Selected(object sender,SelectionChangedEventArgs e) { if (List.SelectedItem is Entry item) Edit(item); }
    private void New(object sender,RoutedEventArgs e)
    {
        Edit(NewEntry());
        EntryKey.Focus();
    }

    private void KindChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!ready || Kind.SelectedIndex < 0) return;
        var kind = (MemoryKind)Kind.SelectedIndex;
        KeyTitle.Text = kind switch { MemoryKind.Term=>"正确写法",MemoryKind.Style=>"文体或触发词（例如 周报）",
            MemoryKind.Fact=>"实体或简称", _=>"短名" };
        ValueTitle.Text = kind switch { MemoryKind.Style=>"偏好",MemoryKind.Fact=>"含义与关系", _=>"正文" };
        bool snippet=kind==MemoryKind.Snippet;
        SnippetOptions.Visibility=See(snippet);
        Define.Visibility=See(!snippet);
        if (snippet) Define.IsExpanded=false;
        ExampleTitle.Visibility=Example.Visibility=See(!snippet);
        SaveButton.Content=snippet ? "保存常用语" : "保存记忆";
        WindowHeading.Text=Filter.SelectedIndex==4 ? "常用语" : "我的记忆";
        Title=WindowHeading.Text+" · 输入助手";
        Ui.SetHint(EntryKey,snippet ? "例如  通过" : "");
        Ui.SetHint(Query,Filter.SelectedIndex==4 ? "搜索常用语" : "搜索记忆");
        EmptyList.Text=Filter.SelectedIndex==4 ? "暂无匹配的常用语" : "暂无匹配的记忆";
        ValuePanel.Visibility = See(kind != MemoryKind.Term);
        AliasPanel.Visibility = See(kind is MemoryKind.Term or MemoryKind.Fact);
        Grants.Visibility = See(kind != MemoryKind.Snippet);
        Hot.Visibility = See(kind == MemoryKind.Term);
        Use.Visibility = See(inserting && kind == MemoryKind.Snippet && current?.State == EntryState.Active &&
            current.Scope.Applies(Context));
    }

    private void Edit(Entry item)
    {
        bool stored = services.Book.All.Any(x=>x.Id == item.Id);
        current = item;
        bool blocked = item.State == EntryState.Blocked;
        var scopes = new List<MemoryScope> { new(ScopeKind.Global,"") };
        if (app.Length>0) scopes.Add(new(ScopeKind.Application,app));
        if (Context.Project.Length>0) scopes.Add(new(ScopeKind.Project,Context.Project));
        scopes.Add(item.Scope);
        Scope.ItemsSource = scopes.Distinct().ToArray();
        Scope.SelectedItem = item.Scope;
        Kind.SelectedIndex = (int)item.Kind;
        KindChanged(this,null!);
        EntryKey.Text = item.Key;
        Meaning.Text = item.Value;
        Aliases.Text = string.Join("、",item.Aliases);
        Excluded.Text = string.Join("、",item.Exclude);
        Example.Text = item.Example;
        Hot.IsChecked = item.SpeechHint;
        EditTitle.Text = (stored ? "编辑" : "新建")+(item.Kind==MemoryKind.Snippet ? "常用语" : "记忆");
        Shortcut.SelectedIndex=(item.ShortcutDigit ?? -1)+1;
        InlineHint.IsChecked=item.SuggestInline;
        OriginBadge.Visibility = See(stored && (item.Automatic || item.State != EntryState.Active));
        Origin.Text = item.Origin + "  ·  " + item.Status;
        if (!stored) List.SelectedItem = null;
        EditorScroll.ScrollToTop();
        Status.Text = "";
        SaveButton.Visibility = See(!blocked);
        Pause.Visibility = See(stored && !blocked);
        Block.Visibility = See(stored && !blocked && item.Kind!=MemoryKind.Snippet);
        Pause.Header = item.State == EntryState.Active ? "暂停使用" : "重新启用";
        Delete.Header = blocked ? "解除排除" : "删除此条";
        Delete.Visibility = See(stored);
        Recipients.Children.Clear();
        if (services.Options.Models.Length > 0)
            Recipients.Children.Add(new TextBlock { Text="允许附加到", Style=(Style)FindResource("Detail"), Margin=new Thickness(0,0,14,0) });
        foreach (var config in services.Options.Models.DistinctBy(x=>x.ConnectionId))
        {
            var c = services.Options.Connections.First(x=>x.Id==config.ConnectionId);
            Recipients.Children.Add(new CheckBox { Content=config.Name, Tag=c.Id, IsChecked=item.Receivers.Contains(c.Id),
                ToolTip=config.Protocol.Managed() ? "本机模型" : c.Address });
        }
        Privacy.Text = services.Options.ShareMemory
            ? "仅在方案也允许且与本次输入有关时附加。"
            : "附加记忆已关闭，可在“隐私与学习”中启用。";
        Explanation.Text = item.Automatic ? $"独立证据 {item.Evidence.Length} 次。手工保存后由你接管。" :
            blocked ? "此范围内不再从同一触发词学习。" : "";
        Evidence.Children.Clear();
        foreach (var proof in item.Evidence.OrderByDescending(x=>x.At).Take(5))
            {
                var row = new DockPanel { Margin=new Thickness(0,6,0,0) };
                var undo = new Button { Content="撤销本次学习", Padding=new Thickness(8,4,8,4) };
                DockPanel.SetDock(undo,Dock.Right);
                undo.Click += async (_,_)=>await Change(()=>services.Book.Undo(proof.Session),"已撤销这一轮的证据。");
                row.Children.Add(undo);
                row.Children.Add(new TextBlock {Text=$"{proof.At.LocalDateTime:g}    {proof.Observation}",
                    TextWrapping=TextWrapping.Wrap, VerticalAlignment=VerticalAlignment.Center});
                Evidence.Children.Add(row);
            }
    }

    private async Task Change(Func<Task> action,string message,bool clear=false)
    {
        IsEnabled=false;
        try
        {
            await action();
            var id = current?.Id;
            LoadProjects();
            Reload();
            Entry? value = clear ? null : services.Book.All.FirstOrDefault(x=>x.Id==id);
            if (value != null && List.Items.Contains(value)) List.SelectedItem = value;
            else Edit(value ?? NewEntry());
            Status.Text = message;
        }
        catch (AssistantException ex) { Status.Text=ex.Message; }
        finally { IsEnabled=true; }
    }

    private async void Save(object sender,RoutedEventArgs e)
    {
        if (current==null) return;
        var kind = (MemoryKind)Kind.SelectedIndex;
        bool named = kind is MemoryKind.Term or MemoryKind.Fact;
        var item = current with
        {
            Kind=kind, Key=EntryKey.Text.Trim(), Scope=(MemoryScope)Scope.SelectedItem,
            Aliases=named ? Split(Aliases.Text) : [], Exclude=named ? Split(Excluded.Text) : [],
            Example=Example.Text.Trim(), Value=kind == MemoryKind.Term ? "" : Meaning.Text,
            ShortcutDigit=kind==MemoryKind.Snippet && Shortcut.SelectedIndex>0 ? Shortcut.SelectedIndex-1 : null,
            SuggestInline=InlineHint.IsChecked==true,
            SpeechHint=kind==MemoryKind.Term && Hot.IsChecked == true,
            Receivers=kind==MemoryKind.Snippet ? [] : Recipients.Children.OfType<CheckBox>()
                .Where(b=>b.IsChecked==true).Select(b=>(Guid)b.Tag).ToArray()
        };
        if (item.ShortcutDigit is int key && item.State!=EntryState.Paused &&
            Application.Current is App program && !program.DigitAvailable(key))
        {
            Status.Text=$"Ctrl+Alt+{key} 已被其他应用占用，请选择另一个数字。";
            return;
        }
        await Change(()=>services.Book.Save(item),"已保存到 " + item.Scope.Label);
    }

    private async void Toggle(object sender,RoutedEventArgs e)
    {
        if (current==null) return;
        if (current is { Kind:MemoryKind.Snippet,State:EntryState.Paused,ShortcutDigit:int digit } &&
            Application.Current is App program && !program.DigitAvailable(digit))
        {
            Status.Text=$"Ctrl+Alt+{digit} 已被其他应用占用，请修改快捷键后恢复。";
            return;
        }
        await Change(()=>services.Book.Pause(current,current.State!=EntryState.Active),"已更新状态。");
    }
    private void Insert(object sender,RoutedEventArgs e)
    {
        if (current is not { Kind:MemoryKind.Snippet,State:EntryState.Active } || !current.Scope.Applies(Context)) return;
        Inserted = current.Value;
        DialogResult=true;
    }
    private bool Confirm(string message) => MessageBox.Show(this,message,"我的记忆",MessageBoxButton.OKCancel,
        MessageBoxImage.Warning, MessageBoxResult.Cancel)==MessageBoxResult.OK;
    private async void Remove(object sender,RoutedEventArgs e)
    {
        if (current==null || !Confirm($"删除“{current.Key}”及其证据？")) return;
        await Change(()=>services.Book.Remove(current.Id),"已删除。",true);
    }
    private async void Ban(object sender,RoutedEventArgs e)
    {
        if (current==null || !Confirm("删除此条内容及证据，仅保留匹配所需的排除规则？")) return;
        await Change(()=>services.Book.Block(current),"已排除，可以在已暂停或排除列表解除。",true);
    }
    private async void Erase(object sender,RoutedEventArgs e)
    {
        if (!Confirm("清空所有项目的记忆、排除规则与学习证据？常用语会保留。此操作无法撤销。")) return;
        await Change(services.Book.Clear,"记忆和证据已清空。",true);
    }

    private void Speak(object sender,RoutedEventArgs e)
    {
        if (Application.Current is App program)
            program.DefineVoice(text=>Statement.Text=text,active=>Voice.Content=active ? "停止" : "说定义");
    }

    private async void Parse(object sender,RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Statement.Text)) { Statement.Focus(); return; }
        Interpret.IsEnabled=false;
        Proposals.Children.Clear();
        var scope = Context.Narrowest;
        var source = Statement.Text;
        try
        {
            var entries = Definitions.Local(source,scope);
            if (entries.Length == 0)
            {
                var plan = services.Options.Resolve(Lane.Text);
                if (plan == null) throw new AssistantException("本机规则未识别。可手工填写，或配置文字模型后解析。");
                if (!plan.Model.Protocol.Managed() && !Confirm($"向 {plan.Receiver} 提交上方记忆说明以解析？只提交这一段。")) return;
                var output = await services.Editor.Edit(plan,Definitions.Request(source),closed.Token);
                if (!IsVisible || Statement.Text != source) return;
                entries = Definitions.Parse(output.Text,scope);
            }
            foreach (var item in entries)
            {
                var b = new Button { Content=item.TypeName+" · "+item.Key, Margin=new Thickness(0,8,8,0) };
                b.Click+=(_,_)=>Edit(item);
                Proposals.Children.Add(b);
            }
            Edit(entries[0]);
            Status.Text="请逐条核对范围和内容。只有点击保存的条目才会生效。";
        }
        catch (AssistantException ex) { Status.Text=ex.Message; }
        catch (OperationCanceledException) { }
        finally { Interpret.IsEnabled=true; }
    }
}
