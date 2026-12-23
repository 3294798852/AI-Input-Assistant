using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal sealed class InputBar : FloatingWindow
{
    internal StackPanel Rows { get; } = new();
    internal string Mode { get; }
    internal TextBox? Editor { get; private set; }
    internal bool Composing { get; private set; }

    internal InputBar(string mode) : base(mode=="快捷输入")
    {
        Mode=mode;
        Title=mode+" · 输入助手";
        Body.Children.Add(Rows);
        if (mode=="快捷输入") QuickControls();
        SourceInitialized+=(_,_)=>{
            if (Editor!=null) ((HwndSource)PresentationSource.FromVisual(this)).AddHook(Composition);
        };
    }

    private void QuickControls()
    {
        var line=new Border { Width=1,Height=14,Margin=new Thickness(3,0,1,0) };
        line.SetResourceReference(Border.BackgroundProperty,"FloatLine");
        Body.Children.Add(line);
        var toggle=new Button { Style=(Style)FindResource("FloatIcon") };
        toggle.Click+=(_,_)=>SetCollapsed(!Host.Floats.Collapsed);
        Body.Children.Add(toggle);
        EnableDrag(toggle);
        void SetCollapsed(bool small)
        {
            Host.Floats.Collapsed=small;
            Grip.Visibility=Rows.Visibility=line.Visibility=small ? Visibility.Collapsed : Visibility.Visible;
            toggle.Content=small ? "展开浮条" : "收起浮条";
            toggle.ToolTip=small ? "点击展开 · 拖动移位 · 右键更多" : "收起浮条 · 右键更多";
            toggle.Width=small ? 25 : 21;
            Ui.SetIcon(toggle,(Geometry)FindResource(small ? "FloatWave" : "FloatFold"));
        }
        SetCollapsed(Host.Floats.Collapsed);

        var menu=ContextMenu=new ContextMenu { Style=(Style)FindResource("FloatMenu") };
        foreach (var option in FloatingTheme.Choices)
        {
            var item=new MenuItem { Header=option.Label };
            menu.Opened+=(_,_)=>item.IsChecked=Host.CurrentBarTheme==option.Value;
            item.Click+=async (_,_)=>await Host.SetToolbar(theme:option.Value);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset=new MenuItem { Header="恢复默认位置" };
        reset.Click+=(_,_)=>ResetPosition();
        menu.Items.Add(reset);
        var hide=new MenuItem { Header="隐藏浮条",ToolTip="可从托盘菜单重新显示" };
        hide.Click+=async (_,_)=>await Host.SetToolbar(visible:false);
        menu.Items.Add(hide);
    }

    internal StackPanel Row()
    {
        var row=new StackPanel { Orientation=Orientation.Horizontal };
        Rows.Children.Add(row);
        return row;
    }

    internal void Paragraph(string content,bool emphasis=false)
    {
        var label=new TextBlock
        {
            Text=content,TextWrapping=TextWrapping.Wrap,FontSize=14,
            FontWeight=emphasis ? FontWeights.SemiBold : FontWeights.Normal,
            Margin=new Thickness(8,5,10,8)
        };
        Rows.Children.Add(new ScrollViewer { Content=label,MaxHeight=emphasis ? 105 : 195,
            MaxWidth=480,VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
    }

    internal Button Action(Panel parent,string text,string icon,Action click,string style="Ghost",string? tip=null)
    {
        var button=new Button { Content=text,Style=(Style)FindResource("Float"+style),ToolTip=tip };
        if (icon.Length>0) Ui.SetIcon(button,(Geometry)FindResource(icon));
        button.Click+=(_,_)=>click();
        parent.Children.Add(button);
        return button;
    }

    internal TextBox Input(Panel parent,string hint,Action submit,Action cancel)
    {
        var box=new TextBox { Width=286,Style=(Style)FindResource("FloatInput"),Margin=new Thickness(1,0,4,0) };
        Ui.SetHint(box,hint);
        AutomationProperties.SetName(box,hint);
        Editor=box;
        parent.Children.Add(box);
        bool enter=false;
        TextCompositionManager.AddPreviewTextInputStartHandler(box,(_,_)=>Composing=true);
        TextCompositionManager.AddPreviewTextInputHandler(box,(_,_)=>Composing=false);
        box.PreviewKeyDown+=(_,e)=>
        {
            if (Composing || e.Key==Key.ImeProcessed) return;
            if (e.Key==Key.Escape) { e.Handled=true; cancel(); }
            if (e.Key==Key.Enter) { e.Handled=true; enter=true; }
        };
        box.PreviewKeyUp+=(_,e)=>
        {
            if (!enter || e.Key!=Key.Enter) return;
            e.Handled=true;
            enter=false;
            if (!Composing) submit();
        };
        return box;
    }

    internal void Reveal(InputField? field)
    {
        Anchor(field);
        if (!IsVisible)
        {
            ShowActivated=Editor!=null;
            Show();
            if (Editor!=null) { Activate(); Keyboard.Focus(Editor); }
        }
        Place();
    }

    private nint Composition(nint h,int msg,nint w,nint l,ref bool handled)
    {
        if (msg==0x10d) Composing=true;
        if (msg==0x10e) Composing=false;
        return 0;
    }
}
