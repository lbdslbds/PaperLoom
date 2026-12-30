using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PaperLoom.Core;

namespace PaperLoom;

public sealed partial class MainPage
{
    private static readonly string[] Themes = ["system", "light", "dark"];
    internal string SavedTheme => _options.Theme;

    private static readonly HttpClient ProbeClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1024 * 1024
    };

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings(_npuInstalling);

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && ThemeBox.SelectedIndex >= 0)
            App.Window.ApplyTheme(Themes[ThemeBox.SelectedIndex]);
    }

    private void Tabs_Changed(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (TermsView is not null && MemoryView is not null) ShowSettingsSection();
    }

    private void ShowSettingsSection()
    {
        var selected = SettingTabs.SelectedItem;
        GeneralView.Visibility = TestButton.Visibility = selected == GeneralTab ? Visibility.Visible : Visibility.Collapsed;
        TermsView.Visibility = selected == TermsTab ? Visibility.Visible : Visibility.Collapsed;
        MemoryView.Visibility = selected == MemoryTab ? Visibility.Visible : Visibility.Collapsed;
        if (selected == MemoryTab && !_loading) UpdateMeter();
    }

    private void OpenSettings(bool terms = false)
    {
        _loading = true;
        ThemeBox.SelectedIndex = Array.IndexOf(Themes, SavedTheme);
        EndpointBox.Text = _options.Endpoint;
        ModelBox.Text = _options.Model;
        KeyBox.Password = _options.ReadKey();
        RateBox.Value = _options.GlobalQps;
        LoadMemoryEditor(_options.Memory);
        LocalTerms.IsOn = _options.LocalTerms;
        ShareTerms.IsChecked = _options.ShareGlossary;
        ExportTerms.IsChecked = _options.ExportGlossary;
        SettingTabs.SelectedItem = terms ? TermsTab : GeneralTab;
        ShowSettingsSection();
        _loading = false;
        Heading.Text = "设置";
        Notice.IsOpen = false;
        Home.Visibility = SettingsButton.Visibility = Connection.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = BackButton.Visibility = SettingsActions.Visibility = Visibility.Visible;
        Refresh();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ShowQueue();

    private void ShowQueue()
    {
        _probe?.Cancel();
        App.Window.ApplyTheme(SavedTheme);
        KeyBox.Password = "";
        Notice.IsOpen = false;
        Heading.Text = "论文翻译";
        SettingsView.Visibility = BackButton.Visibility = SettingsActions.Visibility = Visibility.Collapsed;
        Home.Visibility = SettingsButton.Visibility = Connection.Visibility = Visibility.Visible;
        Refresh();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var memory = ReadMemoryEditor();
            double qps = RateBox.Value;
            if (!double.IsFinite(qps) || qps != Math.Truncate(qps) || qps is < 1 or > RequestBudget.MaxQps)
                throw new ArgumentException($"每秒最大请求数需为 1 至 {RequestBudget.MaxQps} 之间的整数。");
            bool clear = string.IsNullOrWhiteSpace(EndpointBox.Text) && string.IsNullOrWhiteSpace(ModelBox.Text) &&
                         KeyBox.Password.Length == 0;
            var candidate = clear ? new Preferences() :
                _options.WithConnection(EndpointBox.Text, ModelBox.Text, KeyBox.Password);
            if (LocalTerms.IsOn && !_mini.Installed)
                throw new ArgumentException("请先下载并验证 MiniCPM5-2B。");
            var settings = WithOutputOptions(candidate) with
            {
                Theme = Themes[ThemeBox.SelectedIndex],
                GlobalQps = (int)qps, Memory = memory, LocalTerms = LocalTerms.IsOn,
                ShareGlossary = ShareTerms.IsChecked == true, ExportGlossary = ExportTerms.IsChecked == true
            };
            _store.Save(settings);
            _memory.Settings = settings.Memory;
            _budget.Limit = settings.GlobalQps;
            _options = settings;
            if (_engine.Installed && _install is null && _options.IsConfigured()) ShowQueue();
            Refresh();
            Notify("设置已保存。请求上限和内存保护立即生效，模型和术语设置用于新任务。", InfoBarSeverity.Success);
        }
        catch (ArgumentException ex) { Notify(ex.Message, InfoBarSeverity.Warning); }
        catch (Exception) { Notify("保存失败，请检查本地应用数据目录的写入权限。", InfoBarSeverity.Error); }
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_probe is null) Track(TestConnectionAsync());
    }

    private async Task TestConnectionAsync()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _probe = cancel;
        UpdateMeter();
        TestButton.IsEnabled = false;
        TestButton.Content = "测试中…";
        try
        {
            var value = _options.WithConnection(EndpointBox.Text, ModelBox.Text, KeyBox.Password);
            using var data = new MemoryStream();
            using (var writer = new Utf8JsonWriter(data))
            {
                writer.WriteStartObject();
                writer.WriteString("model", value.Model);
                writer.WriteStartArray("messages");
                writer.WriteStartObject();
                writer.WriteString("role", "user");
                writer.WriteString("content", "Reply with OK.");
                writer.WriteEndObject();
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, value.Endpoint + "/chat/completions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", value.ReadKey());
            request.Content = new ByteArrayContent(data.ToArray());
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await _budget.SendAsync(ProbeClient, request, cancel.Token);
            if (!response.IsSuccessStatusCode)
            {
                Notify($"接口返回 HTTP {(int)response.StatusCode}，请检查地址、模型名称与密钥。", InfoBarSeverity.Warning);
                return;
            }
            await response.Content.LoadIntoBufferAsync(1024 * 1024, cancel.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel.Token));
            var choices = json.RootElement.GetProperty("choices");
            if (choices.GetArrayLength() < 1 || !choices[0].TryGetProperty("message", out _)) throw new JsonException();
            Notify("模型已响应。点击「保存设置」后生效。", InfoBarSeverity.Success);
        }
        catch (ArgumentException ex) { Notify(ex.Message, InfoBarSeverity.Warning); }
        catch (OperationCanceledException) when (SettingsView.Visibility == Visibility.Collapsed) { }
        catch (OperationCanceledException) { Notify("模型响应超时。", InfoBarSeverity.Error); }
        catch (HttpRequestException) { Notify("无法连接到模型服务，请检查网络和地址。", InfoBarSeverity.Error); }
        catch (Exception) { Notify("服务未返回有效的 Chat Completions 响应。", InfoBarSeverity.Error); }
        finally
        {
            _probe = null;
            TestButton.IsEnabled = true;
            TestButton.Content = "测试连接";
        }
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_npuInstalling) return;
        if (_install is not null) _install.Cancel();
        else if (!Translating) Track(InstallAsync(assetsOnly: false));
    }

    private void Assets_Click(object sender, RoutedEventArgs e)
    {
        if (!Translating && _install is null) Track(InstallAsync(assetsOnly: true));
    }

    private async Task InstallAsync(bool assetsOnly)
    {
        using var cancel = new CancellationTokenSource();
        _install = cancel;
        Refresh();
        Notice.IsOpen = false;
        var progress = new Progress<string>(message =>
        {
            if (_install == cancel) EngineState.Text = message;
        });
        try
        {
            if (!assetsOnly) await _engine.InstallAsync(progress, cancel.Token);
            await _engine.PrepareAssetsAsync(progress, cancel.Token);
            Notify("BabelDOC 和版面资源已就绪。", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { Notify("已取消下载，可稍后重试。"); }
        catch (Exception ex)
        {
            Notify(ex is IOException or InvalidDataException ? ex.Message :
                "下载失败，请检查网络、磁盘空间和本机权限后重试。", InfoBarSeverity.Error);
        }
        finally
        {
            _install = null;
            Refresh();
        }
    }
}
