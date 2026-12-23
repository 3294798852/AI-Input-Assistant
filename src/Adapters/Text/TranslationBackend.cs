using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using InputAssistant.Core;

namespace InputAssistant.Adapters.Text;

public sealed class TranslationBackend(Transport transport,ITextBackend editor)
{
    private static readonly JsonSerializerOptions Json = new() { Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public Task<Candidate> Translate(Plan plan,TranslationJob job,CancellationToken token)
    {
        if (plan.Model.Protocol.Lane()==Lane.Text) return editor.Edit(plan,job.AsEdit(),token);
        var model=plan.Model;
        return Transport.Timed(model,async ct =>
        {
            var fields=model.Fields;
            Dictionary<string,object> body=[];
            switch (model.Protocol)
            {
                case Protocol.DeepL:
                    body["text"]=new[] { job.Source };
                    if (job.From!="auto") body["source_lang"]=job.From.ToUpperInvariant();
                    body["target_lang"]=job.To switch
                    {
                        "en"=>"EN-US", "zh"=>"ZH-HANS", "pt"=>"PT-PT", _=>job.To.ToUpperInvariant()
                    };
                    body["preserve_formatting"]=true;
                    break;
                case Protocol.CustomTranslation:
                    body[fields.Source]=job.Source;
                    body[fields.From!]=job.From;
                    body[fields.To!]=job.To;
                    break;
                default: throw new AssistantException("请选择翻译服务或文字模型。");
            }
            byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(body,Json);
            if (model.InputByteLimit>0 && bytes.Length>model.InputByteLimit)
                throw new AssistantException("选区超过翻译服务的输入上限，请缩小范围。");
            var content=new ByteArrayContent(bytes);
            content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
            using var doc=await transport.Post(plan,content,ct).ConfigureAwait(false);
            var root=doc.RootElement;
            string text;
            if (model.Protocol==Protocol.DeepL)
            {
                var rows=root.GetProperty("translations");
                if (rows.GetArrayLength()!=1) throw new AssistantException("翻译服务未返回唯一译文。");
                text=rows[0].GetProperty("text").GetString() ?? throw new JsonException();
            }
            else text=Transport.Mapped(root,fields);
            return new Candidate(text,[],[]);
        },token);
    }
}
