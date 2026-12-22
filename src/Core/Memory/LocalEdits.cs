using System.Text.RegularExpressions;

namespace InputAssistant.Core;

// Local use never adds definitions or snippets. Only an unambiguous complete
// project name and a matching list preference can produce a new preview.
public static partial class LocalEdits
{
    public static Candidate? Preview(string source, References references)
    {
        var text = source;
        List<string> reasons = [];
        foreach (var hit in references.Hits.Where(h=>h.Alternative && h.Item.Scope.Kind==ScopeKind.Project &&
            h.Match.Length>=3 && h.Item.Key.Length>=3).DistinctBy(h=>h.Offset).OrderByDescending(h=>h.Offset))
        {
            if (!text.AsSpan(hit.Offset).StartsWith(hit.Match,StringComparison.Ordinal)) continue;
            text=string.Concat(text.AsSpan(0,hit.Offset),hit.Item.Key,text.AsSpan(hit.Offset+hit.Match.Length));
            reasons.Add($"{hit.Item.Origin}术语　{hit.Match} → {hit.Item.Key}");
        }
        foreach (var hit in references.Hits.Where(h=>!h.Conflict && h.Item.Kind==MemoryKind.Style))
        {
            string? formatted=AsList(text,hit.Item);
            if (formatted==null) continue;
            text=formatted;
            reasons.Add($"{hit.Item.Origin}习惯　{hit.Item.Key}分点列出");
            break;
        }
        if (text==source) return null;
        return new(text,reasons.Distinct().ToArray(),[]);
    }

    public static string? AsList(string text, Entry item)
    {
        if (item.Kind!=MemoryKind.Style || item.Value is not ("分点列出" or "分点" or "用列表" or "使用列表" or "分条列出"))
            return null;
        string trimmed=text.TrimStart();
        if (!trimmed.StartsWith(item.Key,StringComparison.Ordinal)) return null;
        int start=text.Length-trimmed.Length+item.Key.Length;
        while (start<text.Length && text[start] is '：' or ':' or '\n' or '\r' or ' ') ++start;
        if (start==text.Length || start==text.Length-trimmed.Length+item.Key.Length) return null;
        var parts=Regex.Split(text[start..],@"(?<=[。！？；])\s*|\r?\n").Where(s=>!string.IsNullOrWhiteSpace(s)).ToArray();
        if (parts.Length<2 || parts.Any(p=>Regex.IsMatch(p,@"^\s*(?:[-*•]|[0-9]+[.、]|[一二三四五六七八九十]+、)"))) return null;
        return text[..start].TrimEnd()+"\r\n"+string.Join("\r\n",parts.Select(s=>"- "+s.Trim()));
    }
}
