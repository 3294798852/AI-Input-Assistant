using System.Windows;
using System.Windows.Media;

namespace InputAssistant.Desktop;

public static class Ui
{
    public static readonly DependencyProperty IconProperty =
        DependencyProperty.RegisterAttached("Icon", typeof(Geometry), typeof(Ui));
    public static Geometry? GetIcon(DependencyObject target) => (Geometry?)target.GetValue(IconProperty);
    public static void SetIcon(DependencyObject target, Geometry? icon) => target.SetValue(IconProperty, icon);

    public static readonly DependencyProperty HintProperty =
        DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(Ui));
    public static string? GetHint(DependencyObject target) => (string?)target.GetValue(HintProperty);
    public static void SetHint(DependencyObject target, string? hint) => target.SetValue(HintProperty, hint);
}
