using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using InputAssistant.Core;
using ICredentials = InputAssistant.Core.ICredentials;

namespace InputAssistant.Adapters;

public sealed class Transport : IDisposable
{
    private readonly Func<Guid,string> readKey;
    private readonly HttpClient client;
    private readonly HttpMessageInvoker sockets;
    private readonly HttpClient? direct;
    private readonly HttpMessageInvoker directSockets;

    public Transport(ICredentials keys, HttpMessageHandler? handler = null) : this(keys.Get,handler) { }

    public static Transport Preview(Guid id, string key) =>
        new(requested => requested==id ? key : throw new AssistantException("试跑凭据与连接不匹配。"),null);

    private Transport(Func<Guid,string> readKey, HttpMessageHandler? handler)
    {
        this.readKey = readKey;
        client = new(handler ?? Handler()) { Timeout = Timeout.InfiniteTimeSpan };
        sockets = new(Handler());
        if (handler==null) direct = new(Handler(false)) { Timeout = Timeout.InfiniteTimeSpan };
        directSockets = new(Handler(false));
    }

    private static SocketsHttpHandler Handler(bool proxy=true) => new()
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = proxy, PooledConnectionLifetime = TimeSpan.FromMinutes(8),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    };

    private void Headers(Plan plan, string? localKey, Action<string,string> add)
    {
        if (localKey != null) { add("Authorization", "Bearer " + localKey); return; }
        var connection = plan.Connection;
        if (connection.Auth != Auth.None)
        {
            if (connection.Credential == null) throw new AssistantException("请先为此连接填写凭据。");
            string key = readKey(connection.Credential.Value);
            switch (connection.Auth)
            {
                case Auth.Bearer: add("Authorization", "Bearer " + key); break;
                case Auth.DeepL: add("Authorization", "DeepL-Auth-Key " + key); break;
                case Auth.Header: add(connection.Header, key); break;
                case Auth.DoubaoLegacy:
                    add("X-Api-App-Key", connection.AuxiliaryId);
                    add("X-Api-Access-Key", key);
                    break;
            }
        }
        if (plan.Model.Protocol == Protocol.Messages)
            add("anthropic-version", plan.Model.Version);
    }

    internal async Task<JsonDocument> Post(Plan plan, HttpContent content, CancellationToken token,
        string? localKey = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, plan.Endpoint) { Content = content };
        Headers(plan, localKey, message.Headers.Add);
        var sender = plan.Endpoint!.IsLoopback ? direct ?? client : client;
        using var response = await sender.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string reason = (int)response.StatusCode switch
            {
                >= 300 and < 400 => "目的地要求重定向，未跟随",
                401 or 403 => "认证或权限不足",
                404 => "请检查端点路径和模型",
                413 => "输入超过服务限制，请主动缩小范围",
                429 => "调用频率或配额受限",
                >= 500 => "服务暂不可用",
                _ => "服务拒绝了本次请求，请核对协议与参数"
            };
            throw new AssistantException($"HTTP {(int)response.StatusCode} · {reason}。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
    }

    internal async Task Connect(Plan plan, ClientWebSocket socket, CancellationToken token)
    {
        Headers(plan, null, socket.Options.SetRequestHeader);
        await socket.ConnectAsync(plan.Endpoint!, plan.Endpoint!.IsLoopback ? directSockets : sockets, token).ConfigureAwait(false);
    }

    internal static async Task<T> Timed<T>(ModelConfig model, Func<CancellationToken, Task<T>> work,
        CancellationToken cancel, bool boundDuration = true)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        if (boundDuration) timeout.CancelAfter(TimeSpan.FromSeconds(model.TimeoutSeconds));
        try
        {
            var value = await work(timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            return value;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        { throw new AssistantException("等待服务超时，未自动重发。"); }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        { throw new AssistantException("返回格式与配置不符，请检查协议、字段和模型输出选项。"); }
        catch (HttpRequestException ex)
        { throw new AssistantException($"无法完成网络请求（{ex.HttpRequestError}），请检查地址与网络。"); }
        catch (WebSocketException ex)
        { throw new AssistantException($"实时连接异常（{ex.WebSocketErrorCode}），未收到完整转写。"); }
        catch (IOException) { throw new AssistantException("未能读完数据，请检查连接与文件。"); }
    }

    internal static string Field(JsonElement root, string path, bool textOnly = false)
    {
        if (path.Length == 0) return "";
        foreach (string segment in path[1..].Split('/'))
        {
            var key = segment.Replace("~1", "/").Replace("~0", "~");
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var child)) root = child;
            else if (root.ValueKind == JsonValueKind.Array && int.TryParse(key, out var i) && i >= 0 &&
                i < root.GetArrayLength()) root = root[i];
            else return "";
        }
        if (textOnly && root.ValueKind != JsonValueKind.String) throw new JsonException();
        return root.ValueKind is JsonValueKind.String or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number
            ? root.ToString() : root.ValueKind is JsonValueKind.Null ? "" : throw new JsonException();
    }

    internal static string Mapped(JsonElement root, Mapping map)
    {
        if (map.Error.Length != 0 && Field(root, map.Error) is not ("" or "False" or "0") ||
            map.Status.Length != 0 && Field(root, map.Status) != map.Success)
            throw new AssistantException("接口返回错误或尚未完成，请检查服务状态。");
        var text = Field(root, map.Result, true);
        return !string.IsNullOrWhiteSpace(text) ? text : throw new AssistantException("指定路径没有返回有效文字。");
    }

    public void Dispose() { client.Dispose(); sockets.Dispose(); direct?.Dispose(); directSockets.Dispose(); }
}
