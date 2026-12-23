using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal partial class ReviewWindow : Window
{
    private sealed record Excerpt(string Left, string Change, string Right);

    // Keep the text on either side of a change intact, even for emoji and combining marks.
    // Only the review window needs these indices. Restore still uses the original UTF-16 span.
    private sealed class Context(string text)
    {
        private static readonly char[] Endings = ['\r','\n','。','？','！'];
        private readonly int[] starts = StringInfo.ParseCombiningCharacters(text);
        private int Index(int offset)
        {
            int i = Array.BinarySearch(starts, offset);
            return i >= 0 ? i : ~i;
        }

        public Excerpt Around(int offset, string change)
        {
            int end = offset + change.Length;
            int startIndex = Index(offset) - 9;
            int endIndex = Index(end) + 9;
            string left = text[(startIndex <= 0 ? 0 : starts[startIndex])..offset];
            string right = text[end..(endIndex >= starts.Length ? text.Length : starts[endIndex])];
            int line = left.LastIndexOfAny(Endings);
            left = line >= 0 ? left[(line + 1)..] : startIndex > 0 ? "…" + left : left;
            line = right.IndexOfAny(Endings);
            right = line >= 0 ? right[..line] : endIndex < starts.Length ? right + "…" : right;
            string mark = change.Length == 0 && left.Length + right.Length == 0 ? "∅" : change.ReplaceLineEndings(" ↵\n");
            return new(left,mark,right);
        }
    }

    private sealed class Row(ChangeSpan change, Context before, Context after)
    {
        internal ChangeSpan Span { get; } = change;
        public bool Revert { get; set; }
        public Excerpt Before { get; } = before.Around(change.BeforeIndex,change.Before);
        public Excerpt After { get; } = after.Around(change.AfterIndex,change.After);
    }

    private readonly Review review;
    private readonly Context current;
    private readonly Row[] latest;
    private Row[]? cumulative;
    public string Result { get; private set; }

    internal ReviewWindow(string previous, string text, Review review)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Result = text;
        current = new(text);
        Issues.Text = string.Join("\n", review.Warnings);
        this.review = review;
        latest = Rows(previous, review.Changes);
        FromStart.Visibility = review.Original == null ? Visibility.Collapsed : Visibility.Visible;
        ItemsList.ItemsSource = latest;
        ShowCount();
    }

    private Row[] Rows(string previous, IReadOnlyList<ChangeSpan> changes)
    {
        var before = new Context(previous);
        return changes.Select(change => new Row(change, before, current)).ToArray();
    }

    private void SwitchBase(object sender, RoutedEventArgs e)
    {
        if (review.Original == null) return;
        cumulative ??= Rows(review.Original, Differences.Between(review.Original,Result));
        ItemsList.ItemsSource = FromStart.IsChecked == true ? cumulative : latest;
        ShowCount();
    }

    private void Mark(object sender, RoutedEventArgs e) => ShowCount();

    private void ShowCount()
    {
        int count = ItemsList.Items.Cast<Row>().Count(row => row.Revert);
        Total.Text = $"{ItemsList.Items.Count} 处修改";
        RestoreButton.IsEnabled = count > 0;
        RestoreButton.Content = count == 0 ? "还原勾选项" : $"还原 {count} 处修改";
    }

    private void Restore(object sender, RoutedEventArgs e)
    {
        string restored = Result;
        foreach (var item in ItemsList.Items.Cast<Row>().Where(x => x.Revert).Reverse())
            restored = item.Span.Restore(restored);
        if (string.IsNullOrWhiteSpace(restored))
        {
            Issues.Text = "勾选的还原会清空正文，请重新选择。";
            return;
        }
        Result = restored;
        DialogResult = true;
    }
}
