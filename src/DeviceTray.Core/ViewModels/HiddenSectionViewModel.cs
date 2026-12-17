using DeviceTray.Core.Localization;
using DeviceTray.Core.Mvvm;

namespace DeviceTray.Core.ViewModels;

/// <summary>
/// "Show hidden devices (N)" link under one flyout section (Bluetooth, Playback or Recording): counts the section's
/// hidden devices and shows or hides them in that section only. The link is visible only while something is hidden.
/// </summary>
public sealed class HiddenSectionViewModel : ObservableObject
{
    private readonly Func<int> _count;
    private readonly Action _rebuild;
    private bool _show;

    public HiddenSectionViewModel(Func<int> count, Action rebuild)
    {
        _count = count;
        _rebuild = rebuild;
        ToggleCommand = new RelayCommand(() => Show = !Show);
    }

    public int Count => _count();

    public bool HasHidden => Count > 0;

    public string Text => _show ? Strings.Get("Flyout_HideHidden") : Strings.Format("Flyout_ShowHidden", Count);

    /// <summary>Hidden devices of this section are listed (dimmed).</summary>
    public bool Show
    {
        get => _show;
        set
        {
            if (SetProperty(ref _show, value))
            {
                OnPropertyChanged(nameof(Text));
                _rebuild();
            }
        }
    }

    public RelayCommand ToggleCommand { get; }

    /// <summary>The section's devices or their hidden flags changed.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(HasHidden));
        OnPropertyChanged(nameof(Text));
    }
}
