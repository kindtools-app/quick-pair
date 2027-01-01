using DeviceTray.Core.Mvvm;
using DeviceTray.Core.Settings;

namespace DeviceTray.Core.ViewModels;

/// <summary>A foldable flyout section. What is folded is kept in the settings; a folded header says what is inside.</summary>
public sealed class SectionViewModel : ObservableObject
{
    private readonly string _key;
    private readonly SettingsManager _settings;
    private readonly Func<bool, string?> _summary;

    /// <param name="summary">Text next to the header; the argument tells whether the section is expanded.</param>
    public SectionViewModel(string key, SettingsManager settings, Func<bool, string?> summary)
    {
        _key = key;
        _settings = settings;
        _summary = summary;
    }

    public bool IsExpanded
    {
        get => !_settings.Current.CollapsedSections.Contains(_key);
        set
        {
            if (value != IsExpanded)
            {
                _settings.Update(s => _ = value ? s.CollapsedSections.Remove(_key) : s.CollapsedSections.Add(_key));
            }
        }
    }

    public string? Summary => _summary(IsExpanded);

    public void Refresh() => OnAllPropertiesChanged();
}
