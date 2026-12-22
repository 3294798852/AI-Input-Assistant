using System.Text.Json;
using System.Text.RegularExpressions;

namespace InputAssistant.Core;

public static partial class Definitions
{
    private sealed record Definition(string Kind, string Key, string? Value, string[]? Aliases);
    private const string Format = """
        把记忆说明拆为独立的手工草案，只返回含 entries 数组的 JSON 对象。示例
        {"entries":[{"kind":"term","key":"API","value":"","aliases":["api"]},{"kind":"style","key":"周报","value":"先写结论","aliases":[]}]}
        term 表示术语，key 为正确写法，aliases 为用户明确给出的别名。style 的 key 为任务类型，value 为写作偏好。
        fact 的 key 为实体，value 为关系。snippet 的 key 为片段名，value 为逐字片段。不要猜身份、项目范围和权限。
        """;
    public static EditRequest Request(string source) =>
        new(EditKind.Define,source,[new(Format,RequirementOrigin.Shortcut)],[],[]);

    public static Entry[] Parse(string json,MemoryScope scope)
    {
        try
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { RespectNullableAnnotations=true };
            using var doc = JsonDocument.Parse(json);
            var data = doc.RootElement;
            if (data.ValueKind==JsonValueKind.Object && !data.TryGetProperty("entries",out data))
                throw new JsonException();
            var rows = data.Deserialize<Definition[]>(options);
            if (rows == null || rows.Length == 0) throw new JsonException();
            return rows.Select(r =>
            {
                if (r == null || r.Key == null) throw new JsonException();
                var kind = r.Kind switch { "term"=> MemoryKind.Term, "fact"=>MemoryKind.Fact,
                    "style"=>MemoryKind.Style, "snippet"=>MemoryKind.Snippet, _=>throw new JsonException() };
                var entry = new Entry(Guid.NewGuid(),kind,scope,r.Key.Trim())
                {
                    Value = r.Value?.Trim() ?? "",
                    Aliases = (r.Aliases ?? []).Where(a=>!string.IsNullOrWhiteSpace(a)).Distinct().ToArray()
                };
                entry.Validate();
                return entry;
            }).ToArray();
        }
        catch (JsonException) { throw new AssistantException("未取得可以编辑的条目，请检查原话或手工填写。"); }
    }

    // Common explicit definitions also work before a text model is available.
    public static Entry[] Local(string source,MemoryScope scope)
    {
        List<Entry> result = [];
        foreach (string line in Regex.Split(source,"[，,。；;\\r\\n]+"))
        {
            string text = line.Trim();
            if (text.Length == 0) continue;
            var project = Project().Match(text);
            if (project.Success)
            {
                scope = new(ScopeKind.Project,project.Groups[1].Value);
                text = text[project.Length..].Trim();
            }
            var spelling = Spelling().Match(text);
            var style = Style().Match(text);
            var alias = Alias().Match(text);
            var title = Title().Match(text);
            if (spelling.Success)
            {
                string key = spelling.Groups[1].Value.ToUpperInvariant();
                result.Add(new Entry(Guid.NewGuid(),MemoryKind.Term,scope,key){Aliases=[key.ToLowerInvariant()]});
            }
            else if (style.Success)
                result.Add(new Entry(Guid.NewGuid(),MemoryKind.Style,scope,style.Groups[1].Value){Value=style.Groups[2].Value});
            else if (title.Success)
            {
                result.Add(new(Guid.NewGuid(),MemoryKind.Term,scope,title.Groups[1].Value));
            }
            else if (alias.Success && result.Count>0 && result[^1].Kind==MemoryKind.Term && result[^1].Scope==scope)
                result[^1] = result[^1] with { Aliases=[..result[^1].Aliases,alias.Groups[1].Value] };
            else if (text.Contains("是本项目的",StringComparison.Ordinal))
            {
                var pair = text.Split("是本项目的",2);
                if (pair.All(x=>x.Length>0)) result.Add(new Entry(Guid.NewGuid(),MemoryKind.Fact,scope,pair[0]){Value=pair[1]});
            }
        }
        return result.ToArray();
    }
    [GeneratedRegex(@"^(?:以后)?在(.{1,32}?)项目(?:里|中)")] private static partial Regex Project();
    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9.-]*)\s*(?:保持|用|都用)大写$")] private static partial Regex Spelling();
    [GeneratedRegex(@"^(周报|日报|月报|邮件|通知|会议纪要|报告|回复|文档)\s*(.+)$")] private static partial Regex Style();
    [GeneratedRegex(@"^(?:常听成|容易听成|别名是|误写为)\s*(.+)$")] private static partial Regex Alias();
    [GeneratedRegex(@"^(?:项目|名字|软件)(?:名)?(?:叫|是)\s*(.+)$")] private static partial Regex Title();
}
