using DeviceTray.Core.Localization;
using DeviceTray.Core.Mvvm;
using DeviceTray.Core.Updates;

namespace DeviceTray.Core.ViewModels;

public enum AppEdition
{
    /// <summary>Microsoft Store (MSIX) package.</summary>
    Store,

    /// <summary>Exe keeping its settings in the Data folder next to it.</summary>
    Portable,

    /// <summary>Exe keeping its settings in the user profile (e.g. installed under Program Files).</summary>
    Standard,
}

/// <summary>The About window: version, edition, links and the manual update check.</summary>
public sealed class AboutViewModel : ObservableObject
{
    private readonly UpdateChecker? _updates;
    private UpdateCheckResult? _result;
    private bool _isChecking;

    /// <param name="updates">Null in the Store build: the Store updates the app.</param>
    public AboutViewModel(Version version, AppEdition edition, UpdateChecker? updates, UpdateCheckResult? lastResult = null)
    {
        Version = version;
        Edition = edition;
        _updates = updates;
        _result = lastResult?.Status == UpdateCheckStatus.UpdateAvailable ? lastResult : null;
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !_isChecking && _updates is not null);
        SkipCommand = new RelayCommand(Skip, () => _result?.Update is not null);
    }

    public Version Version { get; }

    public AppEdition Edition { get; }

    public string VersionText => Strings.Format("About_Version", UpdateChecker.Format(Version));

    public string EditionText => Edition switch
    {
        AppEdition.Store => Strings.Get("About_EditionStore"),
        AppEdition.Portable => Strings.Get("About_EditionPortable"),
        _ => Strings.Get("About_EditionStandard"),
    };

    public string CopyrightText => Strings.Format("About_Copyright", AppLinks.Publisher, AppLinks.LicenseName);

    public bool CanCheckForUpdates => _updates is not null;

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (SetProperty(ref _isChecking, value))
            {
                OnPropertyChanged(nameof(UpdateStatus));
                CheckCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public UpdateInfo? AvailableUpdate => _result?.Update;

    public bool HasUpdate => AvailableUpdate is not null;

    public string UpdateStatus => _isChecking
        ? Strings.Get("About_Checking")
        : _result?.Status switch
        {
            UpdateCheckStatus.UpToDate => Strings.Get("About_UpToDate"),
            UpdateCheckStatus.Failed => Strings.Get("About_CheckFailed"),
            UpdateCheckStatus.UpdateAvailable when _result.Update is { } u => Strings.Format("About_UpdateAvailable", UpdateChecker.Format(u.Version)),
            _ => Strings.Get("About_UpdatesHint"),
        };

    public AsyncRelayCommand CheckCommand { get; }

    public RelayCommand SkipCommand { get; }

    public void RefreshTexts() => OnAllPropertiesChanged();

    private async Task CheckAsync()
    {
        if (_updates is null)
        {
            return;
        }

        IsChecking = true;
        try
        {
            _result = await _updates.CheckAsync(includeSkipped: true).ConfigureAwait(true);
        }
        finally
        {
            IsChecking = false;
            RaiseResult();
        }
    }

    private void Skip()
    {
        if (_result?.Update is { } update)
        {
            _updates?.Skip(update);
            _result = new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            RaiseResult();
        }
    }

    private void RaiseResult()
    {
        OnPropertyChanged(nameof(AvailableUpdate));
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(UpdateStatus));
        SkipCommand.RaiseCanExecuteChanged();
    }
}
