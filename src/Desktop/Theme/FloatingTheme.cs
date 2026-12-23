using System.Windows;
using System.Windows.Media;
using InputAssistant.Core;
using Microsoft.Win32;

namespace InputAssistant.Desktop;

internal sealed class FloatingTheme
{
    internal sealed record Choice<T>(T Value,string Label);
    internal static readonly Choice<BarTheme>[] Choices=
        [new(BarTheme.System,"跟随系统"),new(BarTheme.Light,"浅色"),new(BarTheme.Dark,"深色")];
    internal static readonly Choice<BarSize>[] Sizes=
        [new(BarSize.Small,"小"),new(BarSize.Medium,"中"),new(BarSize.Large,"大")];
    internal static readonly Choice<bool>[] Modes=[new(false,"普通"),new(true,"极简")];

    private const string Personalize=@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private bool? dark;
    private bool? iconsOnly;
    private BarSize? size;

    internal void Apply(Preferences prefs)
    {
        var resources=Application.Current.Resources;
        if (size!=prefs.ToolbarSize)
        {
            size=prefs.ToolbarSize;
            double factor=size switch { BarSize.Medium=>1.15, BarSize.Large=>1.30, _=>1 };
            var scale=new ScaleTransform(factor,factor);
            scale.Freeze();
            resources["FloatScale"]=scale;
        }
        if (iconsOnly!=prefs.ToolbarIconsOnly)
        {
            iconsOnly=prefs.ToolbarIconsOnly;
            resources["FloatActionMode"]=prefs.ToolbarIconsOnly ? "IconOnly" : "Labelled";
        }
        bool next=prefs.ToolbarTheme switch
        {
            BarTheme.Light=>false,
            BarTheme.Dark=>true,
            _=>Registry.GetValue(Personalize,"AppsUseLightTheme",1) is 0
        };
        if (dark==next) return;
        dark=next;
        var converter=new BrushConverter();
        void Set(string name,string light,string night)
        {
            var brush=(SolidColorBrush)converter.ConvertFromString(next ? night : light)!;
            brush.Freeze();
            resources["Float"+name]=brush;
        }
        Set("Surface","#FEFEFF","#303032");
        Set("Line","#D7D8DC","#505053");
        Set("Text","#222327","#F2F2F3");
        Set("Muted","#60626B","#C2C2C8");
        Set("Grip","#9698A1","#98989F");
        Set("Selected","#EBECEF","#48484C");
        Set("Hover","#E2E3E8","#525256");
        Set("Pressed","#D6D7DD","#606064");
        Set("Field","#F5F5F7","#222225");
    }
}
