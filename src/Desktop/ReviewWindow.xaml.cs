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

    public string Result { get; private set; }
    internal ReviewWindow(string text, Review review)
    {
        InitializeComponent();
        Result = text;
        Issues.Text = string.Join("\n",review.Warnings);
        ItemsList.ItemsSource = review.Changes.Select(c => new Row(c)).ToArray();
    }
    private void Restore(object sender, RoutedEventArgs e)
    {
        foreach (var item in ItemsList.Items.Cast<Row>().Where(x => x.Revert).Reverse())
            Result = item.Span.Restore(Result);
        DialogResult = true;
    }
}
