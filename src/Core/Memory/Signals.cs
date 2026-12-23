using System.Text.RegularExpressions;

namespace InputAssistant.Core;

public static partial class Signals
{
    private static readonly string[] Tasks = ["周报","日报","月报","会议纪要","邮件","工作总结","通知"];
    private static readonly string[] Suffixes =
        ["软件","公司","平台","科技","系统","客户端","项目","工程","工作台","接口","实验室","服务","小组","中心","团队","引擎","模块","算法","集团","协议","模型","学院"];
    [GeneratedRegex(@"(?m)^\s*(?:[-*•·]|[0-9]+[.)、]|[一二三四五六七八九十]+、)\s*\S",RegexOptions.NonBacktracking)]
    private static partial Regex ListLines();
    [GeneratedRegex(@"(?:^|[。！\r\n])\s*(?<name>[\p{L}_.-]{2,16})(?<relation>是本项目的|是本组的|是我们项目的|简称)(?<value>[\p{L}_.-]{2,24})\s*(?:[。！\r\n]|$)",RegexOptions.NonBacktracking)]
    private static partial Regex Relationship();
    [GeneratedRegex(@"说|可能|是否|假如|如果|假设|应该|比如|例如|引用|听说|(?:客户|用户|对方)(?:称|表示|反馈|认为|提到|要求)|转述|计划|以后|不是|不叫|不要|暂时|账号|帐号|用户名|密[码钥]|联系|人名|老师|同学|负责人|姓名|地址|期限|日期|金额|周[一二三四五六日]|[年月日元]|[「」“”‘’""'《》？?]",RegexOptions.NonBacktracking)]
    private static partial Regex Uncertain();
    [GeneratedRegex(@"(?:请打开|请把|使用|安装|打开|更新|新建|通知|负责|启动|关于|访问|联系|提交|介绍|这次|今天|明天|昨天|我们|试试|运行|来自|看到|选择|切换到|用|的|到|在|和|给|是|把|将|看|发给|跟|找|与|为|向)",RegexOptions.NonBacktracking)]
    private static partial Regex Boundary();
    [GeneratedRegex(@"[0-9年月日点次元不没未别要否]|禁止|还是|同意|确认|周[一二三四五六日]",RegexOptions.NonBacktracking)]
    private static partial Regex RiskyCorrection();

    public static Observation[] Extract(Feedback edit, MemoryKind[] enabled)
    {
        if (edit.After.Length==0 || edit.Context.Narrowest.Kind==ScopeKind.Global) return [];
        List<Observation> found=[];
        var scope=edit.Context.Narrowest;
        var changes = Differences.Between(edit.Before,edit.After);
        if (enabled.Contains(MemoryKind.Term) && edit.Before.Length>0)
        {
            foreach (var diff in changes)
            {
                if (Term(edit.Before,edit.After,diff) is not { } pair) continue;
                bool directed=edit.Generated && edit.Before==edit.Original &&
                    edit.Requirements is [{ Origin:RequirementOrigin.Keyboard } command] &&
                    Intent.Authorizes(command.Text,pair.From,pair.To);
                if (!directed && !Attribution.Own(edit.Marks,diff.AfterIndex,diff.After.Length,true)) continue;
                if (edit.Generated && !edit.Original.Contains(pair.From,StringComparison.Ordinal)) continue;
                found.Add(new(MemoryKind.Term,scope,pair.From,pair.To,FeedbackSource.Correction));
            }
        }

        if (enabled.Contains(MemoryKind.Style) && edit.Before.Length>0 && edit.Requirements.All(r =>
            !new[]{"列表","分点","分条","一段","段落","这次","仅本次"}.Any(x=>r.Text.Contains(x,StringComparison.Ordinal))))
        {
            string? task=Tasks.FirstOrDefault(t=>edit.After.Contains(t,StringComparison.Ordinal) ||
                edit.Requirements.Any(r=>r.Text.Contains(t,StringComparison.Ordinal)));
            bool wasList=ListLines().Matches(edit.Before).Count>=2;
            bool isList=ListLines().Matches(edit.After).Count>=2;
            if (task!=null && wasList!=isList && changes.Any(x=>x.Before.Length+x.After.Length>0) &&
                edit.Marks.Any(p=>p.Author==Authorship.Keyboard) &&
                changes.Where(d=>d.After.Length>0).All(d=>Attribution.Own(edit.Marks,d.AfterIndex,d.After.Length,true)) &&
                edit.Marks.All(p=>p.Author!=Authorship.Paste))
                found.Add(new(MemoryKind.Style,scope,task,"分点列出",FeedbackSource.Format,isList));
        }

        if (enabled.Contains(MemoryKind.Fact) && scope.Kind==ScopeKind.Project)
        {
            foreach (Match match in Relationship().Matches(edit.After))
            {
                var name=match.Groups["name"];
                var value=match.Groups["value"];
                int length=value.Index+value.Length-name.Index;
                if (!Attribution.Own(edit.Marks,name.Index,length) || Uncertain().IsMatch(match.Value)) continue;
                if (match.Index>0 && edit.After[Math.Max(0,match.Index-8)..match.Index].Contains("说",StringComparison.Ordinal)) continue;
                var origin=Attribution.Own(edit.Marks,name.Index,length,true) ? FeedbackSource.Typed : FeedbackSource.Spoken;
                if (origin==FeedbackSource.Spoken && Intent.NeedsCleaning(edit.After)) continue;
                found.Add(new(MemoryKind.Fact,scope,name.Value,match.Groups["relation"].Value+value.Value,origin));
            }
        }
        return found.GroupBy(x=>(x.Kind,x.Scope,x.Trigger)).Select(g=>g.Last()).ToArray();
    }

    public static (string From,string To)? Term(string before,string after,ChangeSpan change)
    {
        static bool Latin(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' or '+';
        static bool Chinese(char c) => c is >= '\u3400' and <= '\u9fff';
        if (change.After.Length==0 || change.Before.Length==0 ||
            change.After.Length>16 || change.Before.Length>16 ||
            RiskyCorrection().IsMatch(change.Before) || RiskyCorrection().IsMatch(change.After)) return null;
        int i=change.BeforeIndex, j=change.AfterIndex, left=0, right=0;
        int x=i+change.Before.Length, y=j+change.After.Length;
        if (change.Before.All(Latin) && change.After.All(Latin))
        {
            while (i>left && j>left && before[i-left-1]==after[j-left-1] && Latin(before[i-left-1])) left++;
            while (x+right<before.Length && y+right<after.Length &&
                before[x+right]==after[y+right] && Latin(before[x+right])) right++;
        }
        else if (change.Before.All(Chinese) && change.After.All(Chinese))
        {
            while (i>left && j>left && before[i-left-1]==after[j-left-1] && Chinese(before[i-left-1])) left++;
            var prefix=before[(i-left)..i];
            var last=Boundary().Matches(prefix).LastOrDefault();
            if (last!=null) left-=last.Index+last.Length;
            bool anchor=false;
            // Keep an unchanged domain suffix even when the correction is inside the name.
            while (x+right<before.Length && y+right<after.Length && before[x+right]==after[y+right] &&
                   Chinese(before[x+right]) && right<8)
            {
                right++;
                if (Suffixes.Any(s=>before.AsSpan(x,right).EndsWith(s,StringComparison.Ordinal)))
                { anchor=true; break; }
            }
            if (left>4 || !anchor && (left+right+change.Before.Length>5 || change.Before.Length+left<2)) return null;
            if (Regex.IsMatch(before[(i-left)..(x+right)],@"[零〇一二两三四五六七八九十百千万亿]+(?:元|万|次|天|日|岁|个|件|份|年|月|点|分|秒|号|倍|人|周|小时)"))
                return null;
            if (!anchor && (IsNumber(change.Before) || IsNumber(change.After))) return null;
            static bool IsNumber(string s) => s.All(c=>"零〇一二两三四五六七八九十百千万亿".Contains(c));
        }
        else return null;
        string from=before[(i-left)..(x+right)], to=after[(j-left)..(y+right)];
        if (from.Length<2 || to.Length<2 || from==to || !to.Any(char.IsLetter) || !from.Any(char.IsLetter)) return null;
        return (from,to);
    }
}
