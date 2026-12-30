using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using PaperLoom.Core;
using PaperLoom.ViewModels;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PaperLoom;

public sealed partial class MainPage : Page
{
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperLoom");
    private static readonly (string Code, string Label)[] Languages =
    [
        ("en", "英语"), ("zh", "简体中文"), ("zh-TW", "繁体中文"), ("ja", "日语"),
        ("ko", "韩语"), ("fr", "法语"), ("de", "德语"), ("es", "西班牙语"),
        ("it", "意大利语"), ("pt", "葡萄牙语"), ("ru", "俄语")
    ];
    private static readonly string[] Formats = ["both", "dual", "mono"];
    private readonly SettingsStore _store = new(Root);
    private readonly EngineInstaller _engine = new(Root);
    private readonly MemoryGuard _memory = new();
    private readonly MiniCpmInstaller _mini;
    private readonly GlossaryStore _glossary = new(Root);
    private readonly LocalTermQueue _local;
    private bool _npuInstalling;
    private readonly Translator _translator;
    private readonly HashSet<Task> _pending = [];
    private Preferences _options = new();
    private readonly RequestBudget _budget;
    private readonly TranslationQueue _queue;
    private readonly DispatcherTimer _meter = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private CancellationTokenSource? _install;
    private CancellationTokenSource? _probe;
    private bool _loading;
    private string _folder = "";
    public ObservableCollection<PaperJob> Jobs { get; } = [];
    private bool Translating => Jobs.Any(j => j.Active);
    internal bool Busy => _install is not null || Translating || _probe is not null;

    public MainPage()
    {
        InitializeComponent();
        try
        {
            _options = _store.Load();
            _ = _options.ReadKey();
        }
        catch (Exception)
        {
            _options = new();
            Notify("无法读取本机设置，请重新填写模型信息。", InfoBarSeverity.Warning);
        }
        _memory.Settings = _options.Memory;
        _mini = new(Root, _memory);
        _budget = new(_options.GlobalQps);
        _queue = new(_budget, _memory.Read);
        _local = new LocalTermQueue(_mini);
        _translator = new Translator(_engine, new ModelRelay(_budget, _local), _glossary);
        _meter.Tick += (_, _) => UpdateMeter();
        foreach (var (_, label) in Languages)
        {
            SourceBox.Items.Add(label);
            TargetBox.Items.Add(label);
        }
        SourceBox.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => l.Code == _options.Source));
        TargetBox.SelectedIndex = Array.FindIndex(Languages, l => l.Code == _options.Target);
        if (TargetBox.SelectedIndex < 0) TargetBox.SelectedIndex = 1;
        FormatBox.SelectedIndex = Math.Max(0, Array.IndexOf(Formats, _options.Format));
        RateBox.Maximum = RequestBudget.MaxQps;
        InitializeMemoryEditor();
        EndpointBox.TextChanged += (_, _) =>
        {
            if (!_loading) KeyBox.Password = "";
        };
        SetFolder(_options.Output);
        Refresh();
    }

    private void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private void UpdateMeter()
    {
        bool showMemory = SettingsView.Visibility == Visibility.Visible && MemoryView.Visibility == Visibility.Visible;
        if (showMemory) UpdateMemoryAvailable();
        TermSummary.Text = _local.Pending > 0 ? $"NPU 术语提取   ·   待处理 {_local.Pending}" :
            _options.LocalTerms ? "术语   ·   MiniCPM5-2B" : "术语   ·   跟随正文模型";
        var rate = _budget.Snapshot();
        Usage.Text = $"{rate.LastSecond} / {rate.Limit} QPS";
        UsageBar.Value = Math.Min(100, 100d * rate.LastSecond / rate.Limit);
        bool throttled = rate.EffectiveLimit < rate.Limit;
        QueueStatus.Text = rate.Cooldown > TimeSpan.Zero
            ? $"服务限流，{Math.Ceiling(rate.Cooldown.TotalSeconds):0} 秒后重试"
            : _queue.Pause switch
            {
                QueuePause.Memory => "可用内存不足，暂停启动新论文。内存恢复后将自动继续。",
                _ when throttled => $"服务限流，暂时降至 {rate.EffectiveLimit} QPS",
                QueuePause.Capacity => "请求额度已用满，其余论文正在排队。",
                QueuePause.Starting => "正在评估请求余量，准备下一篇。",
                _ when Translating => $"近 5 秒平均 {rate.Average:0.0} QPS · 自动调度中",
                _ => "所有论文共享额度，内存不足时自动等待。"
            };
        if (!showMemory && !Translating && _probe is null && rate.Average == 0 && !throttled && rate.Cooldown == TimeSpan.Zero)
            _meter.Stop();
        else if (!_meter.IsEnabled) _meter.Start();
    }

    private void Refresh()
    {
        int ready = Jobs.Count(j => j.State == JobState.Ready);
        int complete = Jobs.Count(j => j.State == JobState.Complete);
        int active = Jobs.Count(j => j.State == JobState.Running);
        int waiting = Jobs.Count(j => j.State == JobState.Queued);
        bool installed = _engine.Installed;
        bool configured = _options.IsConfigured();
        bool downloading = _install is not null;
        bool haveJobs = Jobs.Count > 0;
        EmptyView.Visibility = haveJobs ? Visibility.Collapsed : Visibility.Visible;
        QueueView.Visibility = haveJobs ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.IsEnabled = complete > 0;
        Counts.Text = $"共 {Jobs.Count} 篇   ·   翻译中 {active}   ·   排队 {waiting}   ·   已完成 {complete}";
        UpdateMeter();
        Connection.Text = _npuInstalling ? "正在准备术语模型" : downloading ? "正在准备翻译引擎" : !installed ? "尚未安装引擎" :
            !configured ? "尚未配置模型" : _options.Model;
        InstallButton.IsEnabled = !Translating && !_npuInstalling;
        AssetsButton.IsEnabled = !Translating && !downloading;
        AssetsButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.Content = downloading && !_npuInstalling ? "取消下载" : installed ? "检查安装" : "下载并安装";
        InstallProgress.Visibility = downloading && !_npuInstalling ? Visibility.Visible : Visibility.Collapsed;
        if (!downloading || _npuInstalling)
            EngineState.Text = $"BabelDOC {EngineInstaller.Version}   ·   " + (installed ? "已安装" : "未安装");
        RefreshTerms();

        bool setup = !installed || !configured || downloading || (_options.LocalTerms && !_mini.Installed);
        StartButton.IsEnabled = setup || ready > 0;
        StartLabel.Text = setup ? (downloading ? "查看下载进度" : "前往设置") :
            ready > 0 ? $"开始翻译 {ready} 篇" : "开始翻译";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StartButton, StartLabel.Text);
        StartIcon.Glyph = setup ? "\uE713" : "\uE768";
        StartHint.Text = _npuInstalling ? "正在准备本地术语模型。" :
            downloading ? "引擎准备完成后即可开始翻译。" :
            _options.LocalTerms && !_mini.Installed ? "请重新安装或关闭本地术语提取。" :
            !installed ? "首次使用，请先安装 BabelDOC 并配置模型。" :
            !configured ? "请填写模型地址、名称和 API 密钥。" :
            "论文内容将发送至所选模型服务。";
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker(App.Window.AppWindow.Id) { Title = "选择一篇或多篇 PDF 论文" };
            picker.FileTypeFilter.Add(".pdf");
            var files = await picker.PickMultipleFilesAsync();
            if (files is not null) AddFiles(files.Select(f => f.Path));
        }
        catch (Exception) { Notify("无法打开文件选择器，请尝试拖入 PDF 文件。", InfoBarSeverity.Error); }
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "添加到翻译队列";
    }

    private async void Files_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            AddFiles(items.OfType<StorageFile>().Select(f => f.Path));
        }
        catch (Exception) { Notify("无法读取拖入的文件。", InfoBarSeverity.Error); }
        finally { deferral.Complete(); }
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        int skipped = 0;
        var seen = new HashSet<string>(Jobs.Where(j => j.Active || j.State == JobState.Ready)
            .Select(j => j.FilePath), StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(path) || !seen.Add(path))
            {
                skipped++;
                continue;
            }
            Jobs.Add(new PaperJob(path));
        }
        Notice.IsOpen = false;
        if (skipped > 0) Notify($"跳过 {skipped} 个重复、不可用或非 PDF 文件。");
        Refresh();
    }

    private void Swap_Click(object sender, RoutedEventArgs e) =>
        (SourceBox.SelectedIndex, TargetBox.SelectedIndex) = (TargetBox.SelectedIndex, SourceBox.SelectedIndex);

    private async void Folder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker(App.Window.AppWindow.Id) { Title = "选择译文保存目录" };
            if (await picker.PickSingleFolderAsync() is { } folder) SetFolder(folder.Path);
        }
        catch (Exception) { Notify("无法选择保存位置。", InfoBarSeverity.Error); }
    }

    private void SetFolder(string path)
    {
        _folder = path;
        FolderText.Text = path.Length == 0 ? "原文件所在目录" : path;
        ToolTipService.SetToolTip(FolderText, FolderText.Text);
        ResetFolder.Visibility = path.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ResetFolder_Click(object sender, RoutedEventArgs e) => SetFolder("");

    private Preferences WithOutputOptions(Preferences settings) => settings with
    {
        Output = _folder,
        Format = Formats[FormatBox.SelectedIndex],
        Source = Languages[SourceBox.SelectedIndex].Code,
        Target = Languages[TargetBox.SelectedIndex].Code
    };

    private void Start_Click(object sender, RoutedEventArgs e) =>
        Start(Jobs.Where(j => j.State == JobState.Ready).ToArray());

    private void Start(PaperJob[] jobs)
    {
        if (_npuInstalling || (_options.LocalTerms && !_mini.Installed))
        {
            OpenSettings(true);
            return;
        }
        if (!_engine.Installed || !_options.IsConfigured() || _install is not null)
        {
            OpenSettings();
            return;
        }
        if (SourceBox.SelectedIndex == TargetBox.SelectedIndex)
        {
            Notify("请选择不同的源语言和目标语言。", InfoBarSeverity.Warning);
            return;
        }
        Notice.IsOpen = false;
        _options = WithOutputOptions(_options);
        try { _store.Save(_options); }
        catch (Exception) { Notify("本次输出选项无法保存，下次打开后需重新设置。", InfoBarSeverity.Warning); }
        foreach (var job in jobs) Track(TranslateJobAsync(job, _options));
        Refresh();
    }

    private async void Track(Task task)
    {
        _pending.Add(task);
        try { await task; }
        catch (Exception) { Notify("任务意外结束，请重试。", InfoBarSeverity.Error); }
        finally { _pending.Remove(task); }
    }

    private async Task TranslateJobAsync(PaperJob job, Preferences options)
    {
        using var cancel = new CancellationTokenSource();
        job.Cancellation = cancel;
        job.Percent = 0;
        job.Update(JobState.Queued, "排队中");
        try
        {
            job.Output = await _queue.RunAsync(async token =>
            {
                job.Update(JobState.Running, options.LocalTerms && !_local.Loaded ? "正在加载 MiniCPM5-2B" : "正在加载引擎");
                Refresh();
                var progress = new Progress<int>(percent =>
                {
                    if (job.Cancellation != cancel || cancel.IsCancellationRequested || !job.Active) return;
                    job.Indeterminate = false;
                    job.Percent = Math.Max(job.Percent, percent);
                    job.Status = $"正在翻译   {job.Percent:0}%";
                });
                return await _translator.TranslateAsync(job.FilePath, options, progress, token);
            }, cancel.Token, () => options.LocalTerms && !_local.Loaded);
            job.Update(JobState.Complete, $"已完成   ·   {options.Source} → {options.Target}");
        }
        catch (OperationCanceledException) { job.Update(JobState.Cancelled, "已取消"); }
        catch (Exception ex)
        {
            job.Update(JobState.Failed, ex switch
            {
                UnauthorizedAccessException => "无法写入保存目录，请更改保存位置。",
                IOException or InvalidOperationException or ArgumentException => ex.Message,
                _ => "翻译失败，请检查引擎与模型设置。"
            });
        }
        finally
        {
            job.Cancellation = null;
            Refresh();
        }
    }

    private void JobAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PaperJob job }) return;
        switch (job.State)
        {
            case JobState.Complete:
                try
                {
                    if (!Directory.Exists(job.Output)) throw new DirectoryNotFoundException();
                    Process.Start(new ProcessStartInfo(job.Output) { UseShellExecute = true });
                }
                catch (Exception) { Notify("无法打开译文目录，文件夹可能已移动。", InfoBarSeverity.Warning); }
                break;
            case JobState.Queued:
            case JobState.Running:
                job.Status = "正在取消";
                job.Cancellation?.Cancel();
                break;
            case JobState.Ready:
                Jobs.Remove(job);
                Refresh();
                break;
            default:
                Start([job]);
                break;
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PaperJob { Active: false } job }) Jobs.Remove(job);
        Refresh();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var job in Jobs.Where(j => j.State == JobState.Complete).ToArray()) Jobs.Remove(job);
        Refresh();
    }

    internal async Task StopAsync()
    {
        _install?.Cancel();
        _probe?.Cancel();
        foreach (var job in Jobs.ToArray()) job.Cancellation?.Cancel();
        try { await Task.WhenAll(_pending.ToArray()); }
        catch (OperationCanceledException) { }
    }
}
