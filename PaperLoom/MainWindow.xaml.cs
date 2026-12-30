using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace PaperLoom;

public sealed partial class MainWindow : Window
{
    private bool _confirming;
    private bool _exiting;

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hWnd);

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        ApplyTheme(Workspace.SavedTheme);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        var scale = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min((int)(1080 * scale), area.Width);
        int height = Math.Min((int)(740 * scale), area.Height);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)(780 * scale), width);
            presenter.PreferredMinimumHeight = Math.Min((int)(540 * scale), height);
        }
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2, width, height));
        AppWindow.Closing += OnClosing;
    }

    internal void ApplyTheme(string theme)
    {
        var (content, caption) = theme switch
        {
            "light" => (ElementTheme.Light, TitleBarTheme.Light),
            "dark" => (ElementTheme.Dark, TitleBarTheme.Dark),
            _ => (ElementTheme.Default, TitleBarTheme.UseDefaultAppMode)
        };
        WindowRoot.RequestedTheme = content;
        if (AppWindowTitleBar.IsCustomizationSupported())
            AppWindow.TitleBar.PreferredTheme = caption;
    }

    internal void ShowAlreadyRunning()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore(true);
        AppWindow.Show(true);
        Activate();
        RunningNotice.IsOpen = true;
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting || !Workspace.Busy) return;
        args.Cancel = true;
        if (_confirming) return;
        _confirming = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Workspace.XamlRoot, Title = "仍有任务正在运行",
                RequestedTheme = WindowRoot.RequestedTheme,
                Content = "退出会取消等待中和进行中的翻译或下载。已经生成的文件会保留。",
                PrimaryButtonText = "取消任务并退出", CloseButtonText = "继续运行",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            Workspace.IsEnabled = false;
            await Workspace.StopAsync();
            _exiting = true;
            Close();
        }
        finally { _confirming = false; }
    }
}
