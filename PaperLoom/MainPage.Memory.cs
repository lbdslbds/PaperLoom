using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PaperLoom.Core;

namespace PaperLoom;

public sealed partial class MainPage
{
    private bool _syncingMemory;

    private void InitializeMemoryEditor()
    {
        foreach (var mode in new[] { SystemAuto, PaperAuto, ModelAuto })
        {
            mode.Checked += MemoryMode_Changed;
            mode.Unchecked += MemoryMode_Changed;
        }
        foreach (var box in new[] { SystemMiB, PaperMiB, ModelMiB })
            box.TextChanged += (_, _) => UpdateMemoryPreview();
    }

    private void MemoryMode_Changed(object sender, RoutedEventArgs e) => UpdateMemoryPreview();

    private void LoadMemoryEditor(MemorySettings settings)
    {
        _syncingMemory = true;
        try
        {
            Set(SystemAuto, SystemMiB, settings.SystemMiB);
            Set(PaperAuto, PaperMiB, settings.PaperMiB);
            Set(ModelAuto, ModelMiB, settings.ModelMiB);
        }
        finally { _syncingMemory = false; }
        UpdateMemoryPreview();

        static void Set(CheckBox mode, TextBox box, int? value)
        {
            mode.IsChecked = value is null;
            if (value is int mib) box.Text = mib.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void ResetMemory_Click(object sender, RoutedEventArgs e)
    {
        LoadMemoryEditor(MemorySettings.Automatic);
        Notify("三项内存预留已恢复为自动。点击「保存设置」后生效。");
    }

    private MemorySettings ReadMemoryEditor() => MemorySettings.FromInputs(
        SystemAuto.IsChecked == true ? null : SystemMiB.Text,
        PaperAuto.IsChecked == true ? null : PaperMiB.Text,
        ModelAuto.IsChecked == true ? null : ModelMiB.Text,
        _memory.Read().Total);

    private static string InGiB(ulong bytes) => $"{bytes / (double)MemorySnapshot.GiB:0.00} GiB";

    private void UpdateMemoryAvailable()
    {
        var memory = _memory.Read();
        MemoryAvailable.Text = memory.Total == 0 ? "暂时无法获取系统内存信息" :
            $"物理内存可用 {InGiB(memory.Available)}   ·   可提交余量 {InGiB(memory.CommitRemaining)}";
    }

    private void UpdateMemoryPreview()
    {
        if (_syncingMemory) return;
        _syncingMemory = true;
        try
        {
            var defaults = _memory.Read() with { Settings = null };
            Sync(SystemAuto, SystemMiB, defaults.SystemReserve);
            Sync(PaperAuto, PaperMiB, defaults.PaperReserve);
            Sync(ModelAuto, ModelMiB, defaults.ModelReserve);
            var preview = defaults with { Settings = ReadMemoryEditor() };
            PaperNeed.Text = InGiB(preview.RequiredForPaper());
            ModelNeed.Text = InGiB(preview.RequiredForModel);
            ColdNeed.Text = InGiB(preview.RequiredForPaper(reserveModel: true));
            MemoryHint.Text = "物理内存可用量和可提交余量均需达到对应值。以上按没有其他论文正在启动估算。";
            MemoryHint.Visibility = Visibility.Visible;
            MemoryError.Visibility = Visibility.Collapsed;
        }
        catch (ArgumentException error)
        {
            PaperNeed.Text = ModelNeed.Text = ColdNeed.Text = "—";
            MemoryHint.Visibility = Visibility.Collapsed;
            MemoryError.Text = error.Message;
            MemoryError.Visibility = Visibility.Visible;
        }
        finally { _syncingMemory = false; }

        static void Sync(CheckBox mode, TextBox box, ulong bytes)
        {
            box.IsEnabled = mode.IsChecked != true;
            if (box.IsEnabled) return;
            var value = Math.Round(bytes / (double)MemorySnapshot.MiB).ToString(CultureInfo.InvariantCulture);
            if (box.Text != value) box.Text = value;
        }
    }
}
