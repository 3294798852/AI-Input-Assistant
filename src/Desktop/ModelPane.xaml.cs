using System;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using InputAssistant.Adapters;
using InputAssistant.Adapters.Text;
using InputAssistant.Core;
using Microsoft.Win32;

namespace InputAssistant.Desktop;

internal partial class ModelPane : UserControl
{
    private Services services = null!;
    private Action<string> say = null!;
    private Lane lane;
    private bool updating;
    private ModelConfig? saved;
    private Connection? existing;
    private CancellationTokenSource? test;
    private Preset Selected => (Preset)PresetBox.SelectedItem;
    private static Visibility See(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    public ModelPane() => InitializeComponent();

    public void Init(Services services, Lane lane, Action<string> say)
    {
        this.services = services;
        this.lane = lane;
        this.say = say;
        updating = true;
        Authentication.ItemsSource = new[] { "无认证", "Bearer", "自定义头", "豆包双头" };
        Format.ItemsSource = new[] { "纯文本", "JSON", "严格结构化" };
        PresetBox.ItemsSource = Preset.All.Where(x => x.Protocol.Lane() == lane).ToArray();
        bool text = lane == Lane.Text;
        TextOptionsPanel.Visibility = BackgroundPermission.Visibility = See(text);
        InputPermission.Content = text ? "允许向此服务发送正文与要求" : "允许向此服务发送本次音频";
        Reload();
    }

    private void Reload()
    {
        updating = true;
        var options = services.Options;
        var all = options.Models.Where(x => x.Protocol.Lane() == lane).ToArray();
        Saved.ItemsSource = all;
        Saved.SelectedItem = all.FirstOrDefault(x => x.Id == options.Active(lane)) ?? all.FirstOrDefault();
        Display(Saved.SelectedItem as ModelConfig);
    }

    private void LoadModel(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && Saved.SelectedItem is ModelConfig m) Display(m);
    }

    private void Add(object sender, RoutedEventArgs e)
    {
        updating = true;
        Saved.SelectedIndex = -1;
        Display(null);
    }

    private void Display(ModelConfig? m, Preset? choice = null)
    {
        updating = true;
        saved = m;
        existing = services.Options.Connections.FirstOrDefault(c => c.Id == m?.ConnectionId);
        var p = choice ?? (m == null ? (Preset)PresetBox.Items[0] :
            Preset.All.FirstOrDefault(x => x.Protocol == m.Protocol && x.Address == existing?.Address)
            ?? Preset.All.First(x => x.Protocol == m.Protocol));
        PresetBox.SelectedItem = p;
        TitleBox.Text = m?.Name ?? p.Title;
        Address.Text = existing?.Address ?? p.Address;
        Exact.IsChecked = existing?.Exact ?? p.Exact;
        Plaintext.IsChecked = existing?.AllowPlaintext ?? false;
        var auth = existing?.Auth ?? p.Auth;
        Authentication.SelectedIndex = (int)auth;
        Header.Text = auth == Auth.DoubaoLegacy ? existing?.AuxiliaryId ?? "" : existing?.Header ?? p.Header;
        Model.Text = m?.Model ?? p.Model;
        Exe.Text = m?.Runtime ?? (p.Protocol == Protocol.Gguf && System.IO.File.Exists(LocalRuntime.BundledPath)
            ? LocalRuntime.Bundled : "");
        Resource.Text = m?.Resource ?? p.Resource;
        InputPermission.IsChecked = m?.AllowInput ?? false;
        Terms.IsChecked = m?.AllowTerms ?? false;
        BackgroundPermission.IsChecked = m?.AllowContext ?? false;
        Secret.Clear();
        Timeout.Text = (m?.TimeoutSeconds ?? (p.Protocol.Managed() ? 240 : 90)).ToString();
        ByteLimit.Text = (m?.InputByteLimit ?? 0).ToString();
        Format.SelectedIndex = (int)(m?.Output ?? OutputShape.Text);
        OutputLimit.Text = (m?.OutputLimit ?? 0).ToString();
        ApiVersion.Text = m?.Version ?? "2023-06-01";
        LanguageCode.Text = m?.Language ?? "zh";
        var fields = m?.Fields ?? new Mapping { Result = p.Result, Audio = p.Title.Contains("whisper.cpp") ? "file" : "audio" };
        Map.Text = JsonSerializer.Serialize(fields, new JsonSerializerOptions { WriteIndented = true });
        bool managed = p.Protocol.Managed();
        Remote.Visibility = InputPermission.Visibility = See(!managed);
        BrowseModel.Visibility = See(managed);
        Runner.Visibility = See(p.Protocol == Protocol.Gguf);
        ResourceSection.Visibility = See(p.Protocol == Protocol.DoubaoStream);
        VersionSection.Visibility = See(p.Protocol == Protocol.Messages);
        SpeechOptions.Visibility = See(lane == Lane.Speech && !managed);
        MappingSection.Visibility = See(p.Protocol is Protocol.CustomSpeech or Protocol.CustomText);
        ModelLabel.Text = p.Protocol switch
        {
            Protocol.Gguf => "GGUF 模型文件",
            Protocol.Zipformer => "Zipformer 模型文件夹",
            Protocol.CustomSpeech or Protocol.CustomText => "模型名（可留空）",
            _ => "模型名或部署 ID"
        };
        History.Text = m?.Tested is { } v ? $"上次测试   {v.Time.LocalDateTime:g}    {v.Mode}    {v.Milliseconds} ms" : "此配置尚未通过调用测试";
        TestButton.IsEnabled = RemoveButton.IsEnabled = m != null;
        Scroller.ScrollToTop();
        updating = false;
        PreviewConnection();
    }

    private void PresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || PresetBox.SelectedIndex < 0) return;
        var next = Selected;
        updating = true;
        Saved.SelectedIndex = -1;
        Display(null, next);
        say("已按预设新建，保存后启用。");
    }

    private Connection ReadConnection()
    {
        var auth = (Auth)Authentication.SelectedIndex;
        return new Connection(Guid.Empty, Address.Text.Trim(), Exact.IsChecked == true, auth,
            auth == Auth.Header ? Header.Text.Trim() : "", null, auth == Auth.DoubaoLegacy ? Header.Text.Trim() : "")
            { AllowPlaintext = Plaintext.IsChecked == true && Connection.NeedsPlaintextConsent(Address.Text) };
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (updating || !IsInitialized || PresetBox.SelectedIndex < 0) return;
        if (sender != Plaintext && Plaintext.IsChecked == true)
        {
            Plaintext.IsChecked = false;
            return;
        }
        Secret.Clear();
        InputPermission.IsChecked = Terms.IsChecked = BackgroundPermission.IsChecked = false;
        PreviewConnection();
    }

    private void PreviewConnection()
    {
        var c = ReadConnection();
        Plaintext.Visibility = See(Connection.NeedsPlaintextConsent(c.Address));
        Credential.Visibility = See(c.Auth != Auth.None);
        CustomHeader.Visibility = See(c.Auth is Auth.Header or Auth.DoubaoLegacy);
        HeaderLabel.Text = c.Auth == Auth.DoubaoLegacy ? "应用 ID" : "认证请求头名称";
        KeyLabel.Text = existing?.SameReceiver(c) == true && existing.Credential != null ?
            "密钥（已保存，留空保持）" : "密钥";
        if (Selected.Protocol.Managed()) return;
        try { Destination.Text = c.Resolve(Selected.Protocol).ToString(); }
        catch (AssistantException ex) { Destination.Text = ex.Message; }
    }

    private static int Number(TextBox box) =>
        int.TryParse(box.Text, out int result) ? result : throw new AssistantException("请检查超时与容量数字。");

    private async void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            var before = services.Options;
            var c = ReadConnection();
            var protocol = Selected.Protocol;
            bool reuse = existing?.SameReceiver(c) == true;
            Guid? write = c.Auth != Auth.None && Secret.SecurePassword.Length > 0 ? Guid.NewGuid() : null;
            if (reuse && write == null) c = existing!;
            else c = c with { Id = Guid.NewGuid(), Credential = write };
            if (c.Auth != Auth.None && c.Credential == null) throw new AssistantException("此接收方需要单独填写密钥。");
            var map = MappingSection.Visibility == Visibility.Visible ?
                JsonSerializer.Deserialize<Mapping>(Map.Text, new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                    RespectNullableAnnotations = true }) ?? throw new JsonException() : new Mapping();
            var model = new ModelConfig(saved?.Id ?? Guid.NewGuid(), TitleBox.Text.Trim(), c.Id, protocol, Model.Text.Trim())
            {
                Runtime = Exe.Text.Trim(), Output = (OutputShape)Format.SelectedIndex, Fields = map,
                AllowInput = InputPermission.IsChecked == true, AllowTerms = Terms.IsChecked == true,
                AllowContext = lane == Lane.Text && BackgroundPermission.IsChecked == true,
                Resource = Resource.Text.Trim(), Version = ApiVersion.Text.Trim(), Language = LanguageCode.Text.Trim(),
                TimeoutSeconds = Number(Timeout), OutputLimit = Number(OutputLimit), InputByteLimit = Number(ByteLimit)
            };
            var plan = Plan.Create(model, c, before.Offline);
            if (saved != null && model == saved with { Tested = null }) model = saved;
            if (!reuse && !protocol.Managed() && MessageBox.Show(Window.GetWindow(this),
                $"{plan.Endpoint}\n{model.Protocol}   ·   {model.Model}\n\n" +
                (lane == Lane.Text ? "仅在发起改稿时提交正文和要求。" : "听写或口述要求时提交录音。") +
                (c.AllowPlaintext ? "\n此连接未加密，传输内容与密钥可能被读取。" : "") +
                (model.AllowTerms ? "\n允许附加相关术语。" : "") + (model.AllowContext ? "\n允许附加相关背景与偏好。" : ""),
                "确认接收方", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
            await Persist(before, before.SaveModel(model,c), "已保存并启用 " + model.Name, write, write == null ? null : Secret.Password);
        }
        catch (AssistantException ex) { say(ex.Message); }
        catch (JsonException) { say("请核对字段映射的 JSON 和字段名。"); }
    }

    private async Task Persist(Preferences before, Preferences next, string success, Guid? key = null, string? value = null)
    {
        IsEnabled = false;
        try
        {
            await services.Settings.Save(before, next, key, value);
            Reload();
            say(success);
        }
        catch (AssistantException ex) { say(ex.Message); }
        finally { IsEnabled = true; }
    }

    private async void Remove(object sender, RoutedEventArgs e)
    {
        if (saved == null || MessageBox.Show(Window.GetWindow(this), $"移除“{saved.Name}”及其独用凭据？模型文件会保留。",
            "删除方案", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var before = services.Options;
        await Persist(before,before.Remove(saved.Id),"已删除。");
    }

    private async void Disable(object sender, RoutedEventArgs e)
    {
        CancelTest();
        var before = services.Options;
        await Persist(before,before.Select(lane,null),"已关闭。已存方案仍可重新启用。");
    }

    public void CancelTest() => test?.Cancel();
    private async void Test(object sender, RoutedEventArgs e)
    {
        if (test != null) { CancelTest(); return; }
        if (saved == null || existing == null) return;
        using var cts = new CancellationTokenSource();
        try
        {
            var before = services.Options;
            var m = saved;
            var c = existing;
            var plan = Plan.Create(m,c,before.Offline);
            if (MessageBox.Show(Window.GetWindow(this), $"{m.Name}  ·  {m.Model}\n{plan.Endpoint?.ToString() ?? plan.Receiver}\n" +
                (lane == Lane.Text ? "将“项目暂定周二交付 v2.1。”改为周四。" : "发送合成测试音频，不使用麦克风。") +
                "\n仅使用已保存配置，调用服务可能计费。", "测试配置", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            test = cts;
            say("正在测试 " + plan.Receiver);
            Saved.IsEnabled = Fields.IsEnabled = SaveButton.IsEnabled = RemoveButton.IsEnabled = false;
            TestButton.Content = "取消测试";
            long start = Stopwatch.GetTimestamp();
            string output = await services.Probe(plan, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            long elapsed = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            string proof = $"{m.Protocol} · {(lane == Lane.Text ? m.Output.ToString() : "识别")}";
            var verified = m with { Tested = new(DateTimeOffset.UtcNow, elapsed, proof) };
            await Persist(before, before with { Models = before.Models.Select(x => x.Id == m.Id ? verified : x).ToArray() },
                $"通过   {plan.Receiver} · {proof} · {elapsed} ms   {output}");
        }
        catch (OperationCanceledException) { say("已取消测试。"); }
        catch (AssistantException ex) { say(ex.Message); }
        finally
        {
            test = null;
            Saved.IsEnabled = Fields.IsEnabled = SaveButton.IsEnabled = true;
            RemoveButton.IsEnabled = saved != null;
            TestButton.Content = "测试已存配置";
        }
    }
    private void Choose(object sender, RoutedEventArgs e)
    {
        if (Selected.Protocol == Protocol.Zipformer)
        {
            var folder = new OpenFolderDialog { Title = "选择模型文件夹" };
            if (folder.ShowDialog() == true) Model.Text = folder.FolderName;
        }
        else
        {
            var file = new OpenFileDialog { Filter = "GGUF 模型|*.gguf" };
            if (file.ShowDialog() == true) Model.Text = file.FileName;
        }
    }
    private void ChooseRuntime(object sender, RoutedEventArgs e)
    {
        var file = new OpenFileDialog { Filter = "llama-server|llama-server.exe" };
        if (file.ShowDialog() == true) Exe.Text = file.FileName;
    }
}
