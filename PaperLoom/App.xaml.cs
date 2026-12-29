using Microsoft.UI.Xaml;
using PaperLoom.Core;

namespace PaperLoom;

public partial class App : Application
{
    private readonly InstanceGate _instance = new();
    internal static MainWindow Window { get; private set; } = null!;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (!_instance.IsPrimary)
        {
            _instance.Dispose();
            Exit();
            return;
        }

        try
        {
            Window = new MainWindow();
        }
        catch (Exception ex)
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "startup.log"), ex.ToString());
            throw;
        }
        var dispatcher = Window.DispatcherQueue;
        _instance.Listen(() => dispatcher.TryEnqueue(Window.ShowAlreadyRunning));
        Window.Closed += (_, _) => _instance.Dispose();
        Window.Activate();
    }
}
