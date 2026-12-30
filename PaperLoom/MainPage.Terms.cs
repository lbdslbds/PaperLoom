using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PaperLoom.Core;

namespace PaperLoom;

public sealed partial class MainPage
{
    private void TermsShortcut_Click(object sender, RoutedEventArgs e) => OpenSettings(true);

    private void Tabs_Changed(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (TermsView is not null) ShowSettingsSection();
    }

    private void ShowSettingsSection()
    {
        bool terms = SettingTabs.SelectedItem == TermsTab;
        GeneralView.Visibility = TestButton.Visibility = terms ? Visibility.Collapsed : Visibility.Visible;
        TermsView.Visibility = terms ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshTerms()
    {
        bool ready = _mini.Installed;
        DownloadNpu.Content = _npuInstalling ? "取消" : _mini.Downloaded ? "重新验证" : "下载并验证";
        DownloadNpu.IsEnabled = !Translating && (_install is null || _npuInstalling);
        LocalTerms.IsEnabled = !_npuInstalling && (ready || LocalTerms.IsOn);
        NpuProgress.Visibility = _npuInstalling ? Visibility.Visible : Visibility.Collapsed;
        if (!_npuInstalling)
            NpuState.Text = ready ? "已安装   ·   本地提取不占用云端请求额度。更改开关后请保存设置。" :
                _mini.Downloaded ? "文件已下载   ·   通过本机 NPU 推理验证后即可启用。" :
                "未安装   ·   模型约 1.58 GB，从魔搭镜像下载。另需安装独立的 OpenVINO 环境，建议预留 4 GB 磁盘空间。";
        EditTerms.IsEnabled = !Busy && SourceBox.SelectedIndex != TargetBox.SelectedIndex;
        if (SettingsView.Visibility != Visibility.Visible || SourceBox.SelectedIndex < 0 || TargetBox.SelectedIndex < 0) return;
        var from = Languages[SourceBox.SelectedIndex];
        var to = Languages[TargetBox.SelectedIndex];
        try
        {
            int count = _glossary.Load(from.Code, to.Code).Length;
            TermDetails.Text = $"{from.Label} → {to.Label}   ·   {count} 条本地术语" +
                (Translating ? "   ·   翻译结束后可编辑" : "   ·   在主页更改语言方向");
        }
        catch (Exception)
        {
            TermDetails.Text = "无法读取本地术语表，请检查文件及目录权限。";
            EditTerms.IsEnabled = false;
        }
    }

    private void DownloadNpu_Click(object sender, RoutedEventArgs e)
    {
        if (_npuInstalling) _install?.Cancel();
        else if (!Translating && _install is null) Track(InstallNpuAsync());
    }

    private async Task InstallNpuAsync()
    {
        using var cancellation = new CancellationTokenSource();
        _install = cancellation;
        _npuInstalling = true;
        Notice.IsOpen = false;
        Refresh();
        var progress = new Progress<string>(message =>
        {
            if (_install == cancellation) NpuState.Text = message;
        });
        try
        {
            await _mini.InstallAsync(progress, cancellation.Token);
            Notify("NPU 推理验证通过。打开本地术语提取并保存设置即可使用。", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { Notify("已取消安装，下次下载可继续。"); }
        catch (Exception error)
        {
            Notify(error is IOException or InvalidDataException ? error.Message :
                "安装失败，请检查魔搭镜像、运行环境和磁盘空间，稍后重试。", InfoBarSeverity.Error);
        }
        finally
        {
            _npuInstalling = false;
            _install = null;
            Refresh();
        }
    }

    private async void EditTerms_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var from = Languages[SourceBox.SelectedIndex];
        var to = Languages[TargetBox.SelectedIndex];
        try
        {
            var terms = _glossary.Load(from.Code, to.Code);
            var input = new TextBox
            {
                Header = "每行填写一个词对，删除整行即可移除。",
                Text = string.Join("\r\n", terms.Select(p => $"{p.Source} = {p.Target}")),
                PlaceholderText = "neural network = 神经网络\r\ngradient descent = 梯度下降",
                AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, IsSpellCheckEnabled = false,
                Height = 230, MinWidth = 350
            };
            ScrollViewer.SetVerticalScrollBarVisibility(input, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(input, ScrollBarVisibility.Auto);
            AutomationProperties.SetAutomationId(input, "TermEditor");
            var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var dialog = new ContentDialog
            {
                Title = $"共享术语表   ·   {from.Label} → {to.Label}",
                PrimaryButtonText = "保存术语表", CloseButtonText = "取消", XamlRoot = XamlRoot,
                Content = new StackPanel { Spacing = 8, Children = { input, feedback } }
            };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try { _glossary.Save(from.Code, to.Code, GlossaryStore.ParseEditor(input.Text)); }
                catch (Exception ex)
                {
                    args.Cancel = true;
                    feedback.Text = ex is ArgumentException ? ex.Message : "写入失败，请检查本地目录权限。";
                }
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                RefreshTerms();
                Notify("术语表已保存。勾选复用选项并保存设置后，新任务会使用该词表。", InfoBarSeverity.Success);
            }
        }
        catch (Exception) { Notify("无法编辑术语表，请检查本地文件。", InfoBarSeverity.Error); }
    }
}
