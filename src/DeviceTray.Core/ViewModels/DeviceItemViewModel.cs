using System.Windows.Input;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Mvvm;
using DeviceTray.Core.Settings;

namespace DeviceTray.Core.ViewModels;

/// <summary>Shared behaviour of rows in the flyout: favorite, hide, rename (inline), display name.</summary>
public abstract class DeviceItemViewModel : ObservableObject
{
    private readonly SettingsManager _settings;

    private string _originalName;
    private bool _isRenaming;
    private string _editName = string.Empty;

    protected DeviceItemViewModel(string id, string originalName, SettingsManager settings)
    {
        Id = id;
        _originalName = originalName;
        _settings = settings;
        ToggleFavoriteCommand = new RelayCommand(() => _settings.SetFavorite(Id, !IsFavorite));
        ToggleHiddenCommand = new RelayCommand(() => _settings.SetHidden(Id, !IsHidden));
        BeginRenameCommand = new RelayCommand(BeginRename);
        CommitRenameCommand = new RelayCommand(CommitRename);
        CancelRenameCommand = new RelayCommand(CancelRename);
        ResetNameCommand = new RelayCommand(() => _settings.Rename(Id, null, _originalName), () => HasCustomName);
    }

    public string Id { get; }

    /// <summary>Re-reads every text after the UI language changed.</summary>
    public void RefreshTexts() => OnAllPropertiesChanged();

    protected SettingsManager Settings => _settings;

    /// <summary>Name reported by Windows.</summary>
    public string OriginalName
    {
        get => _originalName;
        protected set
        {
            if (SetProperty(ref _originalName, value))
            {
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    /// <summary>User's custom name, or the Windows name.</summary>
    public string DisplayName => _settings.DisplayNameFor(Id) ?? OriginalName;

    public bool HasCustomName => _settings.DisplayNameFor(Id) is not null;

    public bool IsFavorite => _settings.IsFavorite(Id);

    public bool IsHidden => _settings.IsHidden(Id);

    public string FavoriteMenuText => IsFavorite ? Strings.Get("Item_RemoveFavorite") : Strings.Get("Item_AddFavorite");

    public string HiddenMenuText => IsHidden ? Strings.Get("Item_Show") : Strings.Get("Item_Hide");

    public bool IsRenaming
    {
        get => _isRenaming;
        private set => SetProperty(ref _isRenaming, value);
    }

    public string EditName
    {
        get => _editName;
        set => SetProperty(ref _editName, value);
    }

    public ICommand ToggleFavoriteCommand { get; }

    public ICommand ToggleHiddenCommand { get; }

    public ICommand BeginRenameCommand { get; }

    public ICommand CommitRenameCommand { get; }

    public ICommand CancelRenameCommand { get; }

    public RelayCommand ResetNameCommand { get; }

    public void BeginRename()
    {
        EditName = DisplayName;
        IsRenaming = true;
    }

    public void CommitRename()
    {
        if (!IsRenaming)
        {
            return;
        }

        IsRenaming = false;
        _settings.Rename(Id, EditName, OriginalName);
    }

    public void CancelRename() => IsRenaming = false;

    /// <summary>Called by the owner after settings changed.</summary>
    public virtual void RefreshSettings()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(HasCustomName));
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(IsHidden));
        OnPropertyChanged(nameof(FavoriteMenuText));
        OnPropertyChanged(nameof(HiddenMenuText));
        ResetNameCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Favorites first, then display name (culture aware, case-insensitive).</summary>
    public static int CompareForDisplay(DeviceItemViewModel a, DeviceItemViewModel b)
    {
        int fav = b.IsFavorite.CompareTo(a.IsFavorite);
        if (fav != 0)
        {
            return fav;
        }

        int name = string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
        return name != 0 ? name : string.CompareOrdinal(a.Id, b.Id);
    }
}
