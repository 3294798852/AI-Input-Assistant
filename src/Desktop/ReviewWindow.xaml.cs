using System.Linq;
using System.Windows;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal partial class ReviewWindow : Window
{
    private sealed class Row(ChangeSpan change)
    {
        internal ChangeSpan Span { get; } = change;
        public bool Revert { get; set; }
        public string Before => Show(Span.Before);
        public string After => Show(Span.After);
        private static string Show(string value) => value.Length == 0 ? "∅" : value.ReplaceLineEndings(" ↵\n");
    }

    private readonly Review review;
    private readonly Row[] latest;
    private Row[]? cumulative;
    public string Result { get; private set; }
    internal ReviewWindow(string text, Review review)
    {
        InitializeComponent();
        Result = text;
        Issues.Text = string.Join("\n",review.Warnings);
        this.review = review;
        latest = review.Changes.Select(c => new Row(c)).ToArray();
        FromStart.Visibility = review.Original==null ? Visibility.Collapsed : Visibility.Visible;
        ItemsList.ItemsSource = latest;
    }

    private void SwitchBase(object sender, RoutedEventArgs e)
    {
        if (review.Original==null) return;
        cumulative ??= Differences.Between(review.Original,Result).Select(c=>new Row(c)).ToArray();
        ItemsList.ItemsSource = FromStart.IsChecked==true ? cumulative : latest;
    }
    private void Restore(object sender, RoutedEventArgs e)
    {
        string restored=Result;
        foreach (var item in ItemsList.Items.Cast<Row>().Where(x => x.Revert).Reverse())
            restored = item.Span.Restore(restored);
        if (string.IsNullOrWhiteSpace(restored))
        {
            Issues.Text="勾选的还原会清空正文，请重新选择。";
            return;
        }
        Result = restored;
        DialogResult = true;
    }
}
