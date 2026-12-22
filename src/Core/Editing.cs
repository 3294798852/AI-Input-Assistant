using System.Text.RegularExpressions;

namespace InputAssistant.Core;

public enum EditKind { Edit, Clean, Define }
public enum RequirementOrigin { Keyboard, Voice, Shortcut }
public sealed record Requirement(string Text, RequirementOrigin Origin);
public sealed record Evidence(string Before, string After);
public sealed record Hint(string Kind, string Key, string Value);
public sealed record EditRequest(EditKind Task, string Source, Requirement[] Instructions, string[] Protected,
    Hint[] Hints);
public sealed record Candidate(string Text, string[] Issues, Evidence[] Revisions)
{
    public Hint[] Attached { get; init; } = [];
}
public sealed record Review(string[] Warnings, IReadOnlyList<ChangeSpan> Changes);
public interface ITextBackend
{
    Task<Candidate> Edit(Plan plan, EditRequest request, CancellationToken token);
}

public sealed record DraftVersion(string Text, Requirement[] Instructions, Review? Review = null,
    string? ModelText = null);

public sealed class Draft(string original = "")
{
    public string Original { get; private set; } = original;
    private readonly List<DraftVersion> versions = [new(original, [])];
    public DraftVersion Current => versions[^1];
    public int Count => versions.Count;
    public int Revision { get; private set; }
    public void Manual(string text)
    {
        if (text == Current.Text) return;
        if (versions.Count == 1 && Original.Length == 0)
        {
            Original = text;
            versions[0] = new(text, []);
        }
        else versions.Add(new(text, Current.Instructions, ModelText: Current.ModelText));
        Revision++;
    }
    public EditRequest Prepare(EditKind task, Requirement input, Hint[]? hints = null)
    {
        if (string.IsNullOrWhiteSpace(Current.Text)) throw new AssistantException("请先填写正文。");
        if (task == EditKind.Edit && string.IsNullOrWhiteSpace(input.Text)) throw new AssistantException("请填写改稿要求。");
        Requirement[] instructions = input.Text.Length > 0 ? [.. Current.Instructions, input] : Current.Instructions;
        return new(task, Current.Text, instructions, Intent.Facts(Current.Text), hints ?? []);
    }
    public bool Accept(int revision, EditRequest request, Candidate value, Review review)
    {
        if (revision != Revision || request.Source != Current.Text) return false;
        versions.Add(new(value.Text, request.Instructions, review, value.Text));
        Revision++;
        return true;
    }
    public void Back()
    {
        if (Count < 2) return;
        versions.RemoveAt(Count - 1);
        Revision++;
    }
    public void Reset()
    {
        versions.RemoveRange(1, Count - 1);
        Revision++;
    }
}

public static partial class Intent
{
    private const RegexOptions Safe = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    [GeneratedRegex("""https?://[^\s，。！；]+|[a-zA-Z]:[\\/][^\s，。！？；]+|[A-Za-z][a-zA-Z0-9_.@+/-]*|星期[一二三四五六日天]|周[一二三四五六日天]|(?:[零〇一二两三四五六七八九十百千万亿]+|\d+(?:[.,:]\d+)*)(?:\s*(?:ms|kg|MB|GB|秒|分钟|年|月|日|天|周|点|元|美元|万|亿|%|％|次|倍|人|个|号|公里))?|不超过|不得|不再|不要|不是|不能|不能少于|不低于|不|别|没有|尚未|还没|没|未|禁止|只|最多|至少|仍待|待定|暂定|可能|是否|预计|一定|务必|保证""", Safe)]
    private static partial Regex Protected();
    [GeneratedRegex("""(?:嗯+|呃+|那个那个|然后然后|改为|说错|不对|，不，|改成|重来|先别|取消刚才)""", Safe)]
    private static partial Regex CleanupSignal();
    [GeneratedRegex(@"[，。！？；、,;!\r\n]+", Safe)]
    private static partial Regex Clause();
    [GeneratedRegex(@"[\d零一二两三四五六七八九十百千万亿]", Safe)]
    private static partial Regex Quantity();

    public static bool NeedsCleaning(string source) =>
        CleanupSignal().IsMatch(source) || source.Length > 48 || source.Count(ch => ch is '，' or '。') >= 3;
    public static string[] Facts(string text) => Protected().Matches(text).Select(m => m.Value).ToArray();

    private static Dictionary<string,List<string>> Bindings(string text)
    {
        var result = new Dictionary<string,List<string>>(StringComparer.Ordinal);
        foreach (var sentence in Clause().Split(text))
        {
            foreach (Match fact in Protected().Matches(sentence))
            {
                if (char.IsAsciiLetter(fact.Value[0]) || !Quantity().IsMatch(fact.Value)) continue;
                string subject = sentence[..fact.Index].Trim();
                if (subject.Length > 12) subject = subject[^12..];
                if (!result.TryGetValue(fact.Value, out var list)) result.Add(fact.Value, list = []);
                list.Add(subject);
            }
        }
        return result;
    }

    public static Review Check(EditRequest request, Candidate candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate.Text) || candidate.Text.Contains('\0'))
            throw new AssistantException("服务没有返回可用成稿。");
        var changes = Differences.Between(request.Source, candidate.Text);
        var warnings = new List<string>();
        var remaining = Facts(candidate.Text).CountBy(x => x).ToDictionary();
        var removed = new List<string>();
        foreach (var item in request.Protected)
        {
            if (remaining.GetValueOrDefault(item) != 0) remaining[item]--;
            else removed.Add(item);
        }
        var added = remaining.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToArray();
        if (removed.Count == 1 && added.Length == 1 && remaining[added[0]] == 1)
        {
            var instruction = request.Instructions.LastOrDefault()?.Text ?? "";
            int index = instruction.IndexOf(removed[0], StringComparison.Ordinal);
            int next = instruction.LastIndexOf(added[0], StringComparison.Ordinal);
            bool explicitChange = index >= 0 && next > index + removed[0].Length &&
                instruction[(index + removed[0].Length)..next].Trim() is "改" or "改为" or "改成" or "换成" or "替换为";
            warnings.Add((explicitChange ? "按要求修改　" : "请核对变更　") + removed[0] + " → " + added[0]);
        }
        else
        {
            if (removed.Count > 0) warnings.Add("请核对删改的事实或限定词　" + string.Join("、", removed.Distinct()));
            if (added.Length > 0) warnings.Add("请核对新增内容　" + string.Join("、", added));
        }
        var owners = Bindings(candidate.Text);
        foreach (var pair in Bindings(request.Source))
        {
            if (!owners.TryGetValue(pair.Key, out var now) ||
                pair.Value.Order(StringComparer.Ordinal).SequenceEqual(now.Order(StringComparer.Ordinal))) continue;
            warnings.Add($"请核对“{pair.Key}”的归属与条件　{string.Join(" / ", pair.Value)} → {string.Join(" / ", now)}");
        }
        if (request.Task == EditKind.Clean && CleanupSignal().IsMatch(request.Source) && candidate.Revisions.Length == 0) warnings.Add("原文中有重复、停顿或改口，请核对最终意思。");
        foreach (var quote in candidate.Revisions)
        {
            if (string.IsNullOrWhiteSpace(quote.Before) || string.IsNullOrWhiteSpace(quote.After) ||
                !request.Source.Contains(quote.Before, StringComparison.Ordinal) ||
                !candidate.Text.Contains(quote.After, StringComparison.Ordinal))
                warnings.Add("模型提供的改口依据与正文不符，请对照原话。");
            else warnings.Add($"改口　{quote.Before} → {quote.After}");
        }
        foreach (var issue in candidate.Issues.Where(x => !string.IsNullOrWhiteSpace(x)))
            warnings.Add("模型提示　" + issue);
        return new(warnings.Distinct().ToArray(), changes);
    }
}
