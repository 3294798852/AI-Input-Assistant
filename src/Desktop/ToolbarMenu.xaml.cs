using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal partial class ToolbarMenu : Popup
{
    private readonly App app=(App)Application.Current;
    private OutsideClick? outside;

    internal ToolbarMenu(InputBar bar,Action reset)
    {
        InitializeComponent();
        PlacementTarget=bar;
        var prefs=app.Options;
        Choices(Modes,FloatingTheme.Modes,prefs.ToolbarIconsOnly,x=>app.SetToolbar(iconsOnly:x));
        Choices(Sizes,FloatingTheme.Sizes,prefs.ToolbarSize,x=>app.SetToolbar(size:x));
        Choices(Themes,FloatingTheme.Choices,prefs.ToolbarTheme,x=>app.SetToolbar(theme:x));
        Reset.Click+=(_,_)=> { IsOpen=false; reset(); };
        Opened+=(_,_)=>outside=new OutsideClick((HwndSource)PresentationSource.FromVisual(bar),
            ()=>IsOpen=false,((HwndSource)PresentationSource.FromVisual(Child)).Handle);
        Closed+=(_,_)=>outside?.Dispose();
    }

    private void Choices<T>(Panel row,FloatingTheme.Choice<T>[] choices,T selected,Func<T,Task> apply)
    {
        foreach (var item in choices)
        {
            bool current=EqualityComparer<T>.Default.Equals(selected,item.Value);
            var button=new Button { Content=item.Label,Margin=new Thickness(1,2,1,2),
                Style=(Style)FindResource(current ? "FloatTonal" : "FloatGhost") };
            AutomationProperties.SetItemStatus(button,current ? "已选择" : "");
            button.Click+=async (_,_)=> { IsOpen=false; await apply(item.Value); };
            row.Children.Add(button);
        }
    }

    private async void HideBar(object sender,RoutedEventArgs e)
    {
        IsOpen=false;
        await app.SetToolbar(visible:false);
    }
}
