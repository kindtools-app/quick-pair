using DeviceTray.Core.Localization;
using DeviceTray.Core.Mvvm;
using Kindtools.Common;
using Kindtools.Common.Updates;

namespace DeviceTray.Core.ViewModels;

/// <summary>Downloads, verifies and installs an update, then restarts the app (exe / portable build only).</summary>
public delegate Task<UpdateInstallResult> InstallUpdate(UpdateInfo update, IProgress<double> progress, CancellationToken cancellationToken);

/// <summary>The About window: version, edition, links, the manual update check and "Install and restart".</summary>
public sealed class AboutViewModel : ObservableObject
{
    private readonly UpdateChecker? _updates;
    private readonly InstallUpdate? _install;
    private UpdateCheckResult? _result;
    private bool _isChecking;
    private bool _isInstalling;
    private double _installProgress;
    private UpdateInstallError? _installError;

    /// <param name="updates">Null in the Store build: the Store updates the app.</param>
    /// <param name="install">Null in the Store build: only the release page is offered then.</param>
    public AboutViewModel(Version version, AppEdition edition, UpdateChecker? updates, UpdateCheckResult? lastResult = null, InstallUpdate? install = null)
    {
        Version = version;
        Edition = edition;
        _updates = updates;
        _install = edition == AppEdition.Store ? null : install;
        _result = lastResult?.Status == UpdateCheckStatus.UpdateAvailable ? lastResult : null;
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !_isChecking && !_isInstalling && _updates is not null);
        SkipCommand = new RelayCommand(Skip, () => _result?.Update is not null && !_isInstalling);
        InstallCommand = new AsyncRelayCommand(InstallAsync, () => CanInstall);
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
                RaiseResult();
                CheckCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public UpdateInfo? AvailableUpdate => _result?.Update;

    public bool HasUpdate => AvailableUpdate is not null;

    /// <summary>The release has an exe to install and this build may replace itself.</summary>
    public bool CanInstall => _install is not null && !_isInstalling && !_isChecking && AvailableUpdate?.CanInstall == true;

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (SetProperty(ref _isInstalling, value))
            {
                RaiseResult();
                CheckCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>0…100 while downloading.</summary>
    public double InstallProgress
    {
        get => _installProgress;
        private set
        {
            if (SetProperty(ref _installProgress, value))
            {
                OnPropertyChanged(nameof(UpdateStatus));
            }
        }
    }

    /// <summary>The last install attempt failed: the status explains why, the release page is the way out.</summary>
    public bool InstallFailed => _installError is not null;

    public string UpdateStatus => _isInstalling
        ? _installProgress < 100 ? Strings.Format("About_Downloading", (int)_installProgress) : Strings.Get("About_Installing")
        : _installError is { } error ? InstallErrorText(error)
        : _isChecking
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

    /// <summary>"Install and restart": on success the app restarts, so the window just stays at "Installing…".</summary>
    public AsyncRelayCommand InstallCommand { get; }

    public static string InstallErrorText(UpdateInstallError error) => error switch
    {
        UpdateInstallError.FolderNotWritable => Strings.Get("About_InstallErrorFolder"),
        UpdateInstallError.Download or UpdateInstallError.Canceled => Strings.Get("About_InstallErrorDownload"),
        UpdateInstallError.Verification => Strings.Get("About_InstallErrorVerify"),
        _ => Strings.Get("About_InstallErrorOther"),
    };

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
            _installError = null;
            _result = await _updates.CheckAsync(includeSkipped: true).ConfigureAwait(true);
        }
        finally
        {
            IsChecking = false;
            RaiseResult();
        }
    }

    private async Task InstallAsync()
    {
        if (_install is null || AvailableUpdate is not { } update)
        {
            return;
        }

        _installError = null;
        InstallProgress = 0;
        IsInstalling = true;
        UpdateInstallResult result;
        try
        {
            result = await _install(update, new Progress<double>(p => InstallProgress = Math.Clamp(p * 100, 0, 100)), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException)
        {
            result = new UpdateInstallResult(UpdateInstallError.Apply, ex.Message);
        }

        if (!result.Succeeded)
        {
            _installError = result.Error;
            IsInstalling = false;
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
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(InstallFailed));
        SkipCommand.RaiseCanExecuteChanged();
        InstallCommand.RaiseCanExecuteChanged();
    }
}
