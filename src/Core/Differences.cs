using System.Globalization;

namespace InputAssistant.Core;

public readonly record struct ChangeSpan(int BeforeIndex, int AfterIndex, string Before, string After)
{
    public string Restore(string text)
    {
        if (AfterIndex > text.Length || !text.AsSpan(AfterIndex).StartsWith(After, StringComparison.Ordinal))
            throw new AssistantException("稿件已变化，请重新对照。");
        return string.Concat(text.AsSpan(0, AfterIndex), Before, text.AsSpan(AfterIndex + After.Length));
    }
}

// Offsets are always UTF-16 indices into the original strings. Myers compares
// paragraphs first and only tokenizes changed regions into extended graphemes.
public static class Differences
{
    public static IReadOnlyList<ChangeSpan> Between(string before, string after)
    {
        var changes = new List<ChangeSpan>();
        if (before == after) return changes;
        Compare(before, after, 0, 0, true, changes);
        return changes;
    }

    private static int[] Boundaries(string text, bool sentences)
    {
        if (!sentences) return [.. StringInfo.ParseCombiningCharacters(text), text.Length];
        List<int> list = [0];
        for (int i = 0; i < text.Length; ++i)
        {
            if (text[i] is not ('\n' or '。' or '！' or '？' or '；')) continue;
            if (i + 1 < text.Length && text[i] != '\n' &&
                CharUnicodeInfo.GetUnicodeCategory(text, i + 1) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
                continue;
            list.Add(i + 1);
        }
        if (list[^1] != text.Length) list.Add(text.Length);
        return list.ToArray();
    }

    private static void Compare(string a, string b, int offsetA, int offsetB, bool coarse, List<ChangeSpan> result)
    {
        var x = Boundaries(a, coarse);
        var y = Boundaries(b, coarse);
        int start = 0, endX = x.Length - 1, endY = y.Length - 1;
        bool Equal(int i, int j) => a.AsSpan(x[i], x[i + 1] - x[i]).SequenceEqual(b.AsSpan(y[j], y[j + 1] - y[j]));
        while (start < endX && start < endY && Equal(start, start)) start++;
        while (endX > start && endY > start && Equal(endX - 1, endY - 1)) { endX--; endY--; }
        int i = start, j = start;
        void Flush(int k, int l)
        {
            if (k == i && l == j) return;
            var old = a[x[i]..x[k]];
            var next = b[y[j]..y[l]];
            if (coarse && old.Length > 0 && next.Length > 0)
                Compare(old, next, offsetA + x[i], offsetB + y[j], false, result);
            else result.Add(new(offsetA + x[i], offsetB + y[j], old, next));
        }
        if (i != endX && j != endY)
        {
            var matches = Align(endX - i, endY - j, (u, v) => Equal(u + start, v + start));
            foreach (var (u, v) in matches)
            {
                Flush(u + start, v + start);
                i = u + start + 1;
                j = v + start + 1;
            }
        }
        Flush(endX, endY);
    }

    private static List<(int, int)> Align(int n, int m, Func<int,int,bool> same)
    {
        var trace = new List<int[]>();
        List<(int,int)> matches = [];
        // Bound the quadratic traceback for completely rewritten passages.
        // A larger edit remains a single reversible change, with no text discarded.
        for (int d = 0; d <= Math.Min(n + m, 1024); d++)
        {
            var row = new int[d + 1];
            int[]? prior = d == 0 ? null : trace[^1];
            for (int p = 0; p <= d; ++p)
            {
                int k = 2 * p - d;
                int x = d == 0 ? 0 : p == 0 || p < d && prior![p - 1] < prior[p] ? prior![p] : prior![p - 1] + 1;
                int y = x - k;
                while (x < n && y < m && same(x, y)) { x++; y++; }
                row[p] = x;
                if (x < n || y < m) continue;
                for (int level = d; level > 0; --level)
                {
                    var previous = trace[level - 1];
                    bool insert = p == 0 || (p < level && previous[p - 1] < previous[p]);
                    if (!insert) --p;
                    int oldX = previous[p], oldY = oldX - (2 * p - level + 1);
                    while (x > oldX && y > oldY) matches.Add((--x, --y));
                    x = oldX;
                    y = oldY;
                }
                while (x > 0 && y > 0) matches.Add((--x, --y));
                matches.Reverse();
                return matches;
            }
            trace.Add(row);
        }
        return matches;
    }
}
