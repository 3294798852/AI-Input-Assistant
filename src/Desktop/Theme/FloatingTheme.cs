using System.Windows;
using System.Windows.Media;
using InputAssistant.Core;
using Microsoft.Win32;

namespace InputAssistant.Desktop;

internal sealed class FloatingTheme
{
    internal sealed record Choice(BarTheme Value,string Label);
    internal static readonly Choice[] Choices=
        [new(BarTheme.System,"跟随系统"),new(BarTheme.Light,"浅色"),new(BarTheme.Dark,"深色")];

    private const string Personalize=@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private bool? dark;

    internal void Apply(BarTheme preference)
    {
        bool next=preference switch
        {
            BarTheme.Light=>false,
            BarTheme.Dark=>true,
            _=>Registry.GetValue(Personalize,"AppsUseLightTheme",1) is 0
        };
        if (dark==next) return;
        dark=next;
        var resources=Application.Current.Resources;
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
