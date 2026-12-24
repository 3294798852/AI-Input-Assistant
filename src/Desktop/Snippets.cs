using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal sealed partial class InputController
{
    private Entry[] matches=[];
    private string suffix="";
    private sealed record Hit(InputField Field,string Typed,Entry[] Choices);

    private static string Label(Entry item,bool scope=false)
    {
        string text=item.Value.TrimStart();
        int end=text.IndexOfAny(['\r','\n']);
        if (end<0) end=text.Length;
        end=Math.Min(22,end);
        if (end>0 && char.IsHighSurrogate(text[end-1])) end--;
        return item.Key+"    "+text[..end]+(end<text.Length ? "…" : "")+(scope ? "   "+item.Scope.Label : "");
    }

    private void Suggest(InputField field,Entry[] entries,string typed)
    {
        if (matches.SequenceEqual(entries) && suffix==typed) { Bar!.Reveal(field); return; }
        var bar=NewBar("常用语候选");
        matches=entries;
        suffix=typed;
        keys.Register(UserAction.Cancel,0x1b,0);
        for (int i=0;i<entries.Length;i++)
        {
            int slot=i,digit=(services.Options.FirstCandidateKey+i)%10;
            var row=bar.Row();
            string hint=i<10 && keys.Register(UserAction.AcceptSnippet,(uint)('0'+digit),1,i) ? $"Alt+{digit}    " : "";
            bar.Action(row,hint+Label(entries[i],entries.Length>1),"",
                async ()=>await app.OnAction(UserAction.AcceptSnippet,slot),i==0 ? "Tonal" : "Ghost",entries[i].Value);
            if (i==0) bar.Action(row,"×","",Cancel,tip:"忽略这次提示");
        }
        bar.Reveal(field);
    }

    internal async Task Snippet(UserAction action,int slot)
    {
        Hit? hit=matches.Length>0 && Location!=null ? new(Location,suffix,matches) : null;
        Entry? chosen=null;
        if (action==UserAction.AcceptSnippet)
        {
            if (hit==null || slot<0 || slot>=hit.Choices.Length) return;
            chosen=hit.Choices[slot];
        }
        if (action==UserAction.DirectSnippet && !services.Book.Snippets.Shortcuts.TryGetValue(slot,out chosen)) return;
        if (!TryBegin(out var token)) return;
        if (chosen!=null && hit!=null && hit.Choices.Contains(chosen))
        {
            await Fill(null,chosen,hit,token);
            return;
        }
        var target=await targets.CaptureAsync();
        if (token.IsCancellationRequested) return;
        if (!target.Writable) { Fail(target.Hint); return; }
        var context=services.Options.Context(target.App);
        if (chosen==null) { Picker(target,context,hit,token); return; }
        if (!chosen.Scope.Applies(context)) { Fail("这条常用语不适用于当前应用或项目。"); return; }
        if (target.Access==Access.Selection && action==UserAction.DirectSnippet)
        {
            if (await Bind(action,token,target)==null) return;
            var bar=Panel("替换选区");
            var row=bar.Row();
            bar.Action(row,"替换选区    "+Label(chosen),"IconCheck",
                async ()=>await Fill(target,chosen,null,token),"Primary",chosen.Value);
            bar.Action(row,"取消","",Cancel);
            bar.Reveal(Location);
            return;
        }
        await Fill(target,chosen,hit,token);
    }

    private async Task ReturnFocus(Target target,InputBar bar,CancellationToken token,Func<Task>? next=null)
    {
        if (Bar!=bar || token.IsCancellationRequested || !bar.IsEnabled) return;
        bar.IsEnabled=false;
        bool restored=await targets.RestoreFocusAsync(target,bar.Handle);
        if (token.IsCancellationRequested) return;
        CloseBar();
        if (next==null) { Cancel(); return; }
        if (!restored) { Fail("原位置已变化，请重新选择。"); return; }
        await next();
    }

    private async Task Fill(Target? target,Entry item,Hit? hit,CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        if (!services.Book.Current(item) || !item.Scope.Applies(services.Options.Context(target?.App ?? hit!.Field.App)))
        {
            Fail("常用语已更改，请重新选择。");
            return;
        }
        CloseBar();
        if (hit!=null && hit.Choices.Contains(item))
        {
            target=await targets.SelectSuffixAsync(hit.Field,hit.Typed,item.Value,token);
            if (token.IsCancellationRequested) return;
            if (!target.Writable) { Fail(target.Hint); return; }
        }
        await Commit(target!,item.Value,token);
    }

    private void Picker(Target target,MemoryContext context,Hit? hit,CancellationToken token)
    {
        var bar=NewBar("查找常用语");
        var row=bar.Row();
        Entry[] entries=[];
        int selected=-1;
        void Dismiss() => _=ReturnFocus(target,bar,token);
        void Choose(Entry item) => _=ReturnFocus(target,bar,token,()=>Fill(target,item,hit,token));
        void Enter()
        {
            if (selected>=0) { Choose(entries[selected]); return; }
            var exact=entries.Where(x=>x.Key.Equals(bar.Editor!.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
            if (exact.Length==1) Choose(exact[0]);
        }
        var input=bar.Input(row,target.Access==Access.Selection ? "按短名查找，选用后替换选区" : "查找常用语短名",Enter,Dismiss);
        bar.Action(row,"管理","IconBook",()=> { Cancel(); app.OpenMemory(target.App,snippets:true); });
        bar.Action(row,"×","",Dismiss,tip:"关闭");
        var list=new StackPanel();
        var size=services.Options.ToolbarSize;
        bar.Rows.Children.Add(new ScrollViewer { Content=list, MaxHeight=Appearance.Dip(size,270),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        void Search()
        {
            list.Children.Clear();
            selected=-1;
            entries=services.Book.Snippets.Search(context,input.Text);
            foreach (var item in entries)
            {
                var button=bar.Action(list,Label(item,true),"",()=>Choose(item),tip:item.Value);
                button.HorizontalContentAlignment=HorizontalAlignment.Left;
                button.MaxWidth=Appearance.Dip(size,498);
            }
            if (entries.Length==0)
            {
                var empty=new TextBlock { Margin=new Thickness(10),Text="未找到常用语，可在管理中添加。" };
                empty.SetResourceReference(TextBlock.FontSizeProperty,"FloatReadingSize");
                empty.SetResourceReference(Control.ForegroundProperty,"FloatMuted");
                list.Children.Add(empty);
            }
        }
        input.TextChanged+=(_,_)=>Search();
        input.PreviewKeyDown+=(_,e)=>
        {
            if (bar.Composing || e.Key is not (Key.Up or Key.Down) || entries.Length==0) return;
            e.Handled=true;
            if (selected>=0) ((Button)list.Children[selected]).ClearValue(Control.BackgroundProperty);
            selected=Math.Clamp(selected+(e.Key==Key.Down ? 1 : -1),0,entries.Length-1);
            var button=(Button)list.Children[selected];
            button.SetResourceReference(Control.BackgroundProperty,"FloatSelected");
            button.BringIntoView();
        };
        Search();
        bar.Reveal(Location);
    }
}
