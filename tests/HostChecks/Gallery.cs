using System.Windows;
using CheckBox = System.Windows.Controls.CheckBox;
using System.Windows.Media;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static T Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.TryDequeue(out var node))
        {
            if (node is T match) return match;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        throw new InvalidOperationException($"Missing {typeof(T).Name} in view");
    }

    // Use the actual WPF templates, a temporary workspace and the loopback fixture.
    // No focus, microphone, clipboard or write-back is needed for these views.
    private static async Task Gallery(Services services, Controlled server, string[] args)
    {
        bool compact = args.Contains("--compact");
        var theme = args.Contains("--dark") ? BarTheme.Dark : args.Contains("--light") ? BarTheme.Light : BarTheme.System;
        if (theme!=BarTheme.System)
            await services.Settings.Save(services.Options,services.Options with { ToolbarTheme=theme });
        string[] only = args.FirstOrDefault(a => a.StartsWith("--only=",StringComparison.Ordinal))?[7..].Split(',') ?? [];
        bool Want(string name) => only.Length == 0 || only.Contains(name);
        static async Task Dismiss(System.Windows.Controls.ContextMenu menu)
        {
            menu.IsOpen = false;
            // Let the menu release its HWND and mouse capture before closing the test window.
            await Until(() => PresentationSource.FromVisual(menu) == null);
        }
        void Open(Window window, bool modal = false)
        {
            window.ShowActivated = window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = SystemParameters.VirtualScreenLeft - 2400;
            window.Top = 0;
            if (compact) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            if (modal) window.ShowDialog();
            else window.Show();
        }
        async Task Snap(Window window, string name)
        {
            var file = (compact ? "small-" : "") + (theme==BarTheme.System ? "" : theme.ToString().ToLowerInvariant()+"-") + name;
            if (args.Contains("--frame")) await CaptureWindow(window, file);
            else Capture(window, file);
            Console.WriteLine($"{name} {window.ActualWidth:F0} x {window.ActualHeight:F0}");
        }

        if (Want("empty"))
        {
            var empty = new DraftWindow(services, () => {});
            Open(empty);
            await Snap(empty, "empty");
            if (args.Contains("--maximize")) await CheckMaximize(empty);
            var body = empty.Body;
            bool ReceivesClick(double x, double y) =>
                empty.InputHitTest(body.TranslatePoint(new System.Windows.Point(x,y), empty)) is DependencyObject hit &&
                (hit == body || body.IsAncestorOf(hit));
            Check(!body.IsReadOnly && ReceivesClick(48,30) && ReceivesClick(body.ActualWidth/2,body.ActualHeight/2),
                "placeholder and blank space both hit the real editor");
            empty.Close();
        }
        if (Want("settings") || Want("privacy") || Want("speech") || Want("local") || Want("translation") || Want("input") || Want("appearance"))
        {
            var settings = new SettingsWindow(services);
            Open(settings);
            if (Want("settings")) await Snap(settings, "settings");
            if (Want("local"))
            {
                var pane = settings.EditorPane;
                pane.PresetBox.IsDropDownOpen = true;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                var popup = (System.Windows.Controls.Primitives.Popup)pane.PresetBox.Template.FindName("PART_Popup",pane.PresetBox);
                Check(popup.IsOpen && popup.Child.RenderSize.Width >= pane.PresetBox.ActualWidth, "preset list fits the selector");
                pane.PresetBox.SelectedItem = pane.PresetBox.Items.Cast<Adapters.Preset>().Single(p => p.Protocol == Protocol.Gguf);
                pane.PresetBox.IsDropDownOpen = false;
                settings.UpdateLayout();
                Check(!pane.Remote.IsVisible && pane.BrowseModel.IsVisible && pane.Runner.IsVisible, "local file controls");
                await Snap(settings, "local");
            }
            if (Want("speech"))
            {
                settings.Tabs.SelectedIndex = 1;
                settings.UpdateLayout();
                var pane = settings.SpeechPane;
                await Snap(settings, "speech");
                pane.Advanced.IsExpanded = true;
                settings.UpdateLayout();
                pane.Scroller.ScrollToBottom();
                await Snap(settings, "speech-advanced");
                Check(pane.MappingSection.IsVisible && pane.Map.Text.Contains("/data/text"), "custom speech fields");
            }
            if (Want("translation"))
            {
                settings.SelectLane(Lane.Translation);
                var pane = settings.TranslationPane;
                await Snap(settings, "translation");
                Check(pane.TextRoute.IsVisible && pane.Bilingual.IsChecked == true && !pane.ConnectionFields.IsVisible &&
                    !pane.Languages.IsVisible && !settings.SavePreferences.IsVisible, "translation starts with current model and Chinese-English");
                pane.Bilingual.IsChecked = false;
                pane.ToLanguage.SelectedValue = "ja";
                pane.Route.SelectedIndex = 1;
                settings.UpdateLayout();
                Check(pane.Credential.IsVisible && !pane.AuthGroup.IsVisible && !pane.ModelRow.IsVisible && !pane.TextRoute.IsVisible &&
                    pane.Address.Text.Contains("api-free.deepl.com"),"DeepL uses an API key, no model name or text prompt");
                await Snap(settings, "translation-api");
                pane.PresetBox.SelectedItem = pane.PresetBox.Items.Cast<Adapters.Preset>().Single(p => p.Protocol == Protocol.CustomTranslation);
                pane.Advanced.IsExpanded = true;
                settings.UpdateLayout();
                Check(pane.Map.IsVisible && pane.Map.Text.Contains("/translatedText") && !pane.Map.Text.Contains("Audio") &&
                    pane.AuthGroup.IsVisible && pane.Languages.IsVisible, "translation mapping and language choices");
                pane.Route.SelectedIndex = 0;
                pane.Guidance.Text = "使用简明的书面语。";
                Click(pane.SaveButton);
                await Until(() => services.Options.Translation.To == "ja");
                await services.Settings.Load();
                Check(services.Options.Translation is { UseTextModel:true, ChineseEnglish:false, From:"auto", To:"ja",
                    Guidance:"使用简明的书面语。" } && services.Options.Translator == null, "save language and prompt without saving draft API");
            }
            if (Want("input"))
            {
                settings.InputTab.IsSelected = true;
                await Snap(settings, "input");
                Check(settings.EditKey.IsVisible && settings.TranslateKey.IsVisible && settings.TranslateKey.SelectedItem is 'Y' &&
                    settings.Device.IsVisible && settings.SavePreferences.IsVisible, "shortcut and device page");
            }
            var newTheme = theme==BarTheme.Light ? BarTheme.Dark : BarTheme.Light;
            if (Want("appearance") || Want("privacy"))
            {
                settings.Tabs.SelectedIndex = 4;
                settings.UpdateLayout();
                if (Want("appearance")) await Snap(settings, "appearance");
                Check((BarTheme)settings.ThemeChoice.SelectedValue==theme && settings.SizeChoice.SelectedValue is BarSize.Small &&
                    settings.IconsOnly.IsChecked==false, "load the theme and default small labelled actions");
                double width = settings.BarPreview.ActualWidth;
                settings.ThemeChoice.SelectedValue = newTheme;
                settings.SizeChoice.SelectedValue = BarSize.Medium;
                settings.IconsOnly.IsChecked = true;
                settings.SizeChoice.SelectedIndex = -1;
                settings.UpdateLayout();
                Check(settings.SizeChoice.SelectedValue is BarSize.Medium && settings.BarPreview.ActualWidth<width &&
                    (double)settings.BarPreview.Resources["FloatIconSize"]==19 &&
                    services.Options.ToolbarTheme==theme && !services.Options.ToolbarIconsOnly, "preview only until saved");
            }
            if (Want("privacy"))
            {
                settings.Tabs.SelectedIndex = 5;
                await Snap(settings, "privacy");
                bool learn = settings.Learn.IsChecked == true;
                settings.Learn.IsChecked = !learn;
                Check(settings.TermLearning.IsEnabled != learn && services.Options.Learn == learn, "privacy choices wait for save");
                settings.TermLearning.IsChecked = true;
                Click(settings.SavePreferences);
                await Until(() => services.Options.Learn != learn);
                Check(settings.TermLearning.IsVisible && services.Options.LearnKinds.Contains(MemoryKind.Term), "save the chosen learning scope");
                await services.Settings.Load();
                Check(services.Options.ToolbarTheme==newTheme && services.Options.ToolbarSize==BarSize.Medium &&
                    services.Options.ToolbarIconsOnly, "reload the saved toolbar theme, size and mode");
                if (Want("appearance"))
                {
                    settings.Tabs.SelectedIndex = 4;
                    await Snap(settings, "appearance-saved");
                }
                await services.Settings.Save(services.Options,services.Options with { ToolbarTheme=theme });
            }
            settings.Close();
        }
        if (Want("notice"))
        {
            using var tape = new AudioTape(new SpeechJob(server.Speech(Protocol.CustomSpeech), []));
            var bar = new Notice("听写中  ·  本机识别", null, ("停止", () => {}), ("取消", () => {}));
            bar.ShowMeter(tape);
            var pcm = Services.Synthetic(tape.Rate);
            int blockSize = tape.Rate / 10 * 2;
            for (int i = 0; i < Math.Min(pcm.Length / blockSize,16); i++)
            {
                tape.Append(pcm.AsSpan(i * blockSize,blockSize));
                await Task.Delay(105);
            }
            var face = (FrameworkElement)bar.Content;
            face.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            face.Arrange(new Rect(face.DesiredSize));
            CaptureVisual(face, "notice");
            Check(!bar.ShowActivated && !bar.ShowInTaskbar, "non-activating notice with synthetic audio");
            tape.Finish();
            bar.Close();
        }
        if (Want("snippets"))
        {
            var phrases=new MemoryWindow(services,"",snippets:true);
            Open(phrases);
            Check(phrases.Kind.SelectedIndex==(int)MemoryKind.Snippet && phrases.InlineHint.IsChecked==true &&
                phrases.Shortcut.SelectedIndex==0,"empty phrase manager starts a global entry");
            phrases.EntryKey.Text="再见";
            phrases.Meaning.Text="感谢你的时间，期待下次交流。";
            Click(phrases.SaveButton);
            await Until(()=>phrases.IsEnabled);
            Check(phrases.List.Items.Count==1,"create phrase in manager");
            await services.Book.Save(new Entry(Guid.NewGuid(),MemoryKind.Snippet,new(ScopeKind.Global,""),"通过")
                {Value="已审阅，同意按此方案推进。"});
            phrases.Query.Text="通过";
            phrases.Query.Clear();
            phrases.List.SelectedIndex=0;
            phrases.Shortcut.SelectedIndex=8;
            Click(phrases.SaveButton);
            await Until(()=>phrases.IsEnabled);
            Check(phrases.List.Items.Count==2 && services.Book.Snippets.Shortcuts[7].Key=="通过","edit dedicated shortcut");
            await Snap(phrases,"snippets");
            phrases.Close();
        }
        if (!Want("new") && !Want("memory") && !Want("voice") && !Want("draft") && !Want("review")) return;
        var connection = new Connection(Guid.NewGuid(), server.Address + "/group/v1");
        var model = new ModelConfig(Guid.NewGuid(), "本机编辑", connection.Id, Protocol.Chat, "controlled") { AllowInput = true };
        var prefs = services.Options;
        await services.Settings.Save(prefs, prefs.SaveModel(model,connection) with { Project = "蓝途" });
        var project = new MemoryScope(ScopeKind.Project, "蓝途");
        var general = new MemoryScope(ScopeKind.Global, "");
        await services.Book.Save(new Entry(Guid.NewGuid(), MemoryKind.Snippet, general, "邮件落款") { Value = "顺颂时祺" });
        await services.Book.Save(new Entry(Guid.NewGuid(), MemoryKind.Fact, project, "小组例会") { Value = "产品、设计与研发一起参加" });
        await services.Book.Save(new Entry(Guid.NewGuid(), MemoryKind.Style, general, "项目周报") { Value = "先写结论，再列出进展和风险" });
        await services.Book.Save(new Entry(Guid.NewGuid(), MemoryKind.Term, project, "云端同步") { Aliases = ["云端同布"] });
        var term = new Entry(Guid.NewGuid(), MemoryKind.Term, project, "蓝途软件")
            { Aliases = ["蓝图软件", "蓝涂软件"], Exclude = ["规划蓝图"], Example = "蓝途软件将在本周发布新版本。" };
        await services.Book.Save(term);
        if (Want("memory") || Want("new"))
        {
            var memory = new MemoryWindow(services, "Notepad");
            Open(memory);
            if (Want("new"))
            {
                memory.Define.IsExpanded = true;
                memory.Statement.Text = "软件叫蓝途软件，常听成蓝图软件";
                Click(memory.Interpret);
                Check(memory.EntryKey.Text == term.Key && memory.Aliases.Text == "蓝图软件", "manual definition");
                await Snap(memory, "new");
                memory.Define.IsExpanded = false;
            }
            memory.Query.Text = "蓝图软件";
            Check(memory.List.Items.Count == 1, "memory search by alias");
            memory.Query.Clear();
            memory.List.SelectedItem = memory.List.Items.Cast<Entry>().Single(x => x.Id == term.Id);
            Check(memory.EntryKey.Text == term.Key && memory.Aliases.Text.Contains("蓝图软件"), "memory details");
            if (Want("memory"))
            {
                await Snap(memory, "memory");
                memory.Example.Text = "即将发布蓝途软件。";
                Click(memory.SaveButton);
                await Until(() => memory.IsEnabled);
                Check(memory.List.SelectedItem is Entry updated && updated.Example == memory.Example.Text, "selected row after save");
                Click(memory.More);
                Check(memory.More.ContextMenu.IsOpen && memory.Pause.IsVisible, "memory actions");
                await Dismiss(memory.More.ContextMenu);
                memory.ProjectPanel.IsExpanded = true;
                memory.Grants.IsExpanded = true;
                memory.UpdateLayout();
                Check(memory.Hot.IsVisible && memory.Recipients.IsVisible, "memory grants");
                var text = (System.Windows.Controls.TextBox)memory.Project.Template.FindName("PART_EditableTextBox",memory.Project);
                text.Text = "新项目";
                Check(memory.Project.Text == text.Text, "type into project selector");
            }
            memory.Close();
        }
        if (Want("voice"))
        {
            var voice = new DraftWindow(services,()=>{});
            voice.ReceiveBody("麻烦帮我确认一下，蓝途软件的新版本能按计划发布吗？");
            var tape = new AudioTape(new SpeechJob(server.Speech(Protocol.CustomSpeech), []));
            tape.Append(Services.Synthetic(tape.Rate));
            tape.Finish();
            voice.Attach(tape);
            Open(voice);
            await Snap(voice, "voice");
            voice.Close();
        }

        const string source = "各位好，蓝途软件 v2.1 原定于周二下午发布。\r\n这次主要是优化云端同步的速度，也修复了离线编辑时偶尔丢失格式的问题。请大家在发布前完成最后一轮检查。";
        const string instruction = "把周二改为周四，简化第二段，保留版本号和检查要求。";
        const string output = "各位好，蓝途软件 v2.1 将于周四下午发布。\r\n本次提升了云端同步速度，修复了离线编辑偶尔丢失格式的问题。请大家在发布前完成最后一轮检查。";
        if (Want("draft"))
        {
            server.Example = (source, instruction, output);
            var draft = new DraftWindow(services,()=>{});
            draft.Body.Text=source;
            Open(draft);
            draft.Instruction.Text = instruction;
            Click(draft.Generate);
            await Until(() => !draft.Busy);
            Check(draft.Body.Text == output && draft.Alert.IsVisible && draft.CopyButton.IsEnabled, "controlled revision · " + draft.Status.Text);
            if (compact) draft.Instruction.Text = "保留日期和版本号，\r\n补充一行提醒，\r\n写成简明的通知。";
            await Snap(draft, "draft");
            var commands = draft.Body.ContextMenu!;
            commands.PlacementTarget = draft.Body;
            commands.IsOpen = true;
            await Until(() => commands.IsVisible);
            await Dismiss(commands);
            Click(draft.History);
            Check(draft.History.ContextMenu.IsOpen && draft.BackItem.IsVisible && draft.Version.Text.Contains("第 2 稿"),
                "revision menu and history");
            draft.OriginalPanel.IsChecked = true;
            draft.OriginalPanel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Check(draft.Original.IsVisible && draft.Original.Text == source, "on-demand source text");
            await Dismiss(draft.History.ContextMenu);
            Click(draft.Quick);
            Check(draft.Quick.ContextMenu.IsOpen, "quick editing menu");
            await Dismiss(draft.Quick.ContextMenu);
            draft.Close();
        }
        if (Want("review"))
        {
            var request = new Draft(source).Prepare(EditKind.Edit, new(instruction,RequirementOrigin.Keyboard));
            var changes = Intent.Check(request, new(output,[],[]),source);
            var review = new ReviewWindow(source,output,changes);
            review.ContentRendered += async (_,_) =>
            {
                int index = changes.Changes.ToList().FindIndex(c => c.After == "四");
                var list = review.ItemsList;
                review.UpdateLayout();
                list.ScrollIntoView(list.Items[index]);
                list.UpdateLayout();
                var row = list.ItemContainerGenerator.ContainerFromIndex(index) ??
                    throw new InvalidOperationException($"Missing row {index} of {list.Items.Count}, size {list.ActualWidth}x{list.ActualHeight}");
                var box = Descendant<CheckBox>(row);
                box.SetCurrentValue(CheckBox.IsCheckedProperty, true);
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                await Snap(review, "review");
                Click(review.RestoreButton);
            };
            Open(review, modal: true);
            Check(review.Result == output.Replace("周四","周二"), "restore only the selected date");
        }
    }
}
