using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;

namespace PaperLoom.ViewModels;

public enum JobState { Ready, Queued, Running, Complete, Cancelled, Failed }

public sealed partial class PaperJob(string path) : ObservableObject
{
    public string FilePath { get; } = path;
    public string Name { get; } = Path.GetFileName(path);
    public string? Output { get; set; }
    public JobState State { get; private set; } = JobState.Ready;
    public bool Active => State is JobState.Queued or JobState.Running;
    public CancellationTokenSource? Cancellation { get; set; }

    [ObservableProperty] public partial string Status { get; set; } = "待翻译";
    [ObservableProperty] public partial string ActionText { get; set; } = "移除";
    [ObservableProperty] public partial double Percent { get; set; }
    [ObservableProperty] public partial bool Indeterminate { get; set; }
    [ObservableProperty] public partial Visibility ProgressVisible { get; set; } = Visibility.Collapsed;
    [ObservableProperty] public partial Visibility RemoveVisible { get; set; } = Visibility.Collapsed;

    public void Update(JobState state, string message)
    {
        State = state;
        Status = message;
        ActionText = state switch
        {
            JobState.Queued or JobState.Running => "取消",
            JobState.Complete => "打开目录",
            JobState.Cancelled or JobState.Failed => "重试",
            _ => "移除"
        };
        Indeterminate = state == JobState.Running;
        ProgressVisible = state == JobState.Running ? Visibility.Visible : Visibility.Collapsed;
        RemoveVisible = !Active && state != JobState.Ready ? Visibility.Visible : Visibility.Collapsed;
    }
}
