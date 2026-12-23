#nullable enable
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class AccountListItemViewModel : ObservableObject
{
    private readonly AccountModalViewModel _owner;
    public LauncherAccount Account { get; }

    public string Id => Account.Id;
    public string Username => Account.Username;
    public string TypeBadge => Account.Type switch
    {
        AccountType.CapeLand => "CapeLand",
        AccountType.Microsoft => "MSA",
        AccountType.ElyBy => "Ely.by",
        _ => "Оффлайн"
    };

    [ObservableProperty] private bool _isActive;

    public AccountListItemViewModel(LauncherAccount account, string? activeId, AccountModalViewModel owner)
    {
        Account = account;
        _owner = owner;
        _isActive = string.Equals(account.Id, activeId, StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private void Select() => _owner.SelectAccount(Account);

    [RelayCommand]
    private void Delete() => _owner.DeleteAccount(Account);
}

public sealed partial class AccountModalViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private byte[]? _pendingNewSkinBytes;
    private byte[]? _pendingNewCapeBytes;
    private CancellationTokenSource? _msaCts;

    public ObservableCollection<AccountListItemViewModel> Accounts { get; } = new();

    public string Username => _main.PlayerUsername;
    public string Rank => _main.PlayerRank;
    public int BioLength => BioInput?.Length ?? 0;

    public bool IsCapeLandAccount => _main.CurrentProfile?.Type == AccountType.CapeLand;
    public bool IsMicrosoftAccount => _main.CurrentProfile?.Type == AccountType.Microsoft;
    public bool IsOfflineAccount => _main.CurrentProfile?.Type == AccountType.Offline;
    public bool IsElyByAccount => _main.CurrentProfile?.Type == AccountType.ElyBy;
    public bool CanPickSkin => IsCapeLandAccount || IsOfflineAccount;
    public bool CanPickCape => IsCapeLandAccount;
    public bool CanEditBio => IsCapeLandAccount;
    public bool CanSave => IsCapeLandAccount || IsOfflineAccount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BioLength))]
    private string _bioInput;

    [ObservableProperty] private byte[]? _previewSkinBytes;
    [ObservableProperty] private byte[]? _previewCapeBytes;
    [ObservableProperty] private int _inspectTrigger;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _statusColor = "#A1A1AA";
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private bool _isStatusSuccess;
    [ObservableProperty] private bool _isSaving;

    [ObservableProperty] private bool _isAddAccountMode;
    [ObservableProperty] private AccountType _addMode = AccountType.CapeLand;
    [ObservableProperty] private string _addLoginInput = string.Empty;
    [ObservableProperty] private string _addPasswordInput = string.Empty;
    [ObservableProperty] private bool _isAddPasswordVisible;
    [ObservableProperty] private string _addOfflineNickInput = string.Empty;
    [ObservableProperty] private MicrosoftDeviceCodeInfo? _pendingMsaCode;
    [ObservableProperty] private bool _isAddingAccount;

    public bool IsAddCapeLand => AddMode == AccountType.CapeLand;
    public bool IsAddMicrosoft => AddMode == AccountType.Microsoft;
    public bool IsAddElyBy => AddMode == AccountType.ElyBy;
    public bool IsAddOffline => AddMode == AccountType.Offline;

    public AccountModalViewModel(MainViewModel main)
    {
        _main = main;
        _bioInput = main.CurrentProfile?.Bio ?? string.Empty;
        _previewSkinBytes = main.PlayerSkinBytes;
        _previewCapeBytes = main.PlayerCapeBytes;
        ReloadAccounts();
    }

    partial void OnStatusColorChanged(string value)
    {
        IsStatusError = string.Equals(value, "#F87171", StringComparison.OrdinalIgnoreCase);
        IsStatusSuccess = string.Equals(value, "#E4E4E7", StringComparison.OrdinalIgnoreCase);
    }

    partial void OnAddModeChanged(AccountType value)
    {
        OnPropertyChanged(nameof(IsAddCapeLand));
        OnPropertyChanged(nameof(IsAddMicrosoft));
        OnPropertyChanged(nameof(IsAddElyBy));
        OnPropertyChanged(nameof(IsAddOffline));
        StatusText = string.Empty;
        IsStatusError = false;
        IsStatusSuccess = false;
    }

    private void ReloadAccounts()
    {
        Accounts.Clear();
        string? activeId = _main.CurrentProfile?.Id;
        foreach (var acc in _main.AuthService.GetAccounts())
        {
            Accounts.Add(new AccountListItemViewModel(acc, activeId, this));
        }
    }

    private void SyncFromActiveAccount()
    {
        _pendingNewSkinBytes = null;
        _pendingNewCapeBytes = null;
        BioInput = _main.CurrentProfile?.Bio ?? string.Empty;
        PreviewSkinBytes = _main.PlayerSkinBytes;
        PreviewCapeBytes = _main.PlayerCapeBytes;
        InspectTrigger++;

        OnPropertyChanged(nameof(Username));
        OnPropertyChanged(nameof(Rank));
        OnPropertyChanged(nameof(IsCapeLandAccount));
        OnPropertyChanged(nameof(IsMicrosoftAccount));
        OnPropertyChanged(nameof(IsOfflineAccount));
        OnPropertyChanged(nameof(IsElyByAccount));
        OnPropertyChanged(nameof(CanPickSkin));
        OnPropertyChanged(nameof(CanPickCape));
        OnPropertyChanged(nameof(CanEditBio));
        OnPropertyChanged(nameof(CanSave));
        ReloadAccounts();
    }

    public void SelectAccount(LauncherAccount account)
    {
        if (string.Equals(account.Id, _main.CurrentProfile?.Id, StringComparison.OrdinalIgnoreCase))
            return;

        _main.ActivateStoredAccount(account);
        IsAddAccountMode = false;
        StatusText = string.Empty;
        IsStatusError = false;
        IsStatusSuccess = false;
        SyncFromActiveAccount();
    }

    public void DeleteAccount(LauncherAccount account)
    {
        _main.RemoveAccount(account.Id);
        if (_main.CurrentProfile == null)
        {
            _main.CloseActiveModal();
            return;
        }
        SyncFromActiveAccount();
    }

    public void StagePreviewSkin(byte[] pngBytes)
    {
        AuthService.ValidateSkinPng(pngBytes);
        _pendingNewSkinBytes = pngBytes;
        PreviewSkinBytes = pngBytes;
        InspectTrigger++;
        IsStatusError = false;
        IsStatusSuccess = false;
        StatusText = "Скин выбран. Нажмите галочку для сохранения.";
    }

    public void StagePreviewCape(byte[] pngBytes)
    {
        AuthService.ValidateCapePng(pngBytes);
        _pendingNewCapeBytes = pngBytes;
        PreviewCapeBytes = pngBytes;
        InspectTrigger++;
        IsStatusError = false;
        IsStatusSuccess = false;
        StatusText = "Плащ выбран. Нажмите галочку для сохранения.";
    }

    [RelayCommand]
    private void ToggleAddAccountMode()
    {
        if (IsAddAccountMode)
        {
            CancelAddMicrosoft();
            IsAddAccountMode = false;
        }
        else
        {
            IsAddAccountMode = true;
        }
        StatusText = string.Empty;
        IsStatusError = false;
        IsStatusSuccess = false;
    }

    [RelayCommand]
    private void SetAddCapeLand() => AddMode = AccountType.CapeLand;

    [RelayCommand]
    private void SetAddMicrosoft() => AddMode = AccountType.Microsoft;

    [RelayCommand]
    private void SetAddElyBy() => AddMode = AccountType.ElyBy;

    [RelayCommand]
    private void SetAddOffline() => AddMode = AccountType.Offline;

    [RelayCommand]
    private void ToggleAddPasswordVisibility() => IsAddPasswordVisible = !IsAddPasswordVisible;

    [RelayCommand]
    private async Task AddCapeLandAsync()
    {
        if (IsAddingAccount) return;
        IsAddingAccount = true;
        IsStatusError = false;
        IsStatusSuccess = false;
        StatusText = "Вход в CapeLand...";

        try
        {
            LauncherAccount account = await _main.AuthService.LoginCapeLandAsync(AddLoginInput, AddPasswordInput);
            AddLoginInput = string.Empty;
            AddPasswordInput = string.Empty;
            IsAddPasswordVisible = false;
            _main.ActivateStoredAccount(account);
            IsAddAccountMode = false;
            SyncFromActiveAccount();
            IsStatusSuccess = true;
            StatusText = $"Аккаунт {account.Username} добавлен";
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusText = ex.Message;
        }
        finally
        {
            IsAddingAccount = false;
        }
    }

    [RelayCommand]
    private void AddOffline()
    {
        IsStatusError = false;
        IsStatusSuccess = false;
        try
        {
            LauncherAccount account = _main.AuthService.AddOrSelectOfflineAccount(AddOfflineNickInput);
            AddOfflineNickInput = string.Empty;
            _main.ActivateStoredAccount(account);
            IsAddAccountMode = false;
            SyncFromActiveAccount();
            IsStatusSuccess = true;
            StatusText = $"Оффлайн-профиль {account.Username} активен";
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusText = ex.Message;
        }
    }

    [RelayCommand]
    private async Task StartAddMicrosoftAsync()
    {
        if (IsAddingAccount) return;
        _msaCts?.Cancel();
        _msaCts?.Dispose();
        _msaCts = new CancellationTokenSource();
        CancellationToken ct = _msaCts.Token;

        IsAddingAccount = true;
        IsStatusError = false;
        IsStatusSuccess = false;
        StatusText = "Запрос кода Microsoft...";

        try
        {
            MicrosoftDeviceCodeInfo codeInfo = await _main.AuthService.StartMicrosoftDeviceCodeAsync(ct);
            PendingMsaCode = codeInfo;
            StatusText = "Откройте ссылку и введите код в браузере.";
            OpenUrl(codeInfo.VerificationUri);

            LauncherAccount account = await _main.AuthService.PollMicrosoftDeviceCodeAsync(codeInfo, ct);
            PendingMsaCode = null;
            _main.ActivateStoredAccount(account);
            IsAddAccountMode = false;
            SyncFromActiveAccount();
            IsStatusSuccess = true;
            StatusText = $"Аккаунт {account.Username} подключён";
        }
        catch (OperationCanceledException)
        {
            StatusText = string.Empty;
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusText = ex.Message;
        }
        finally
        {
            PendingMsaCode = null;
            IsAddingAccount = false;
        }
    }

    [RelayCommand]
    private void CancelAddMicrosoft()
    {
        _msaCts?.Cancel();
        PendingMsaCode = null;
        IsAddingAccount = false;
    }

    [RelayCommand]
    private async Task AddElyByAsync()
    {
        if (IsAddingAccount) return;
        IsAddingAccount = true;
        IsStatusError = false;
        IsStatusSuccess = false;
        StatusText = "Ожидание авторизации Ely.by в браузере...";

        try
        {
            LauncherAccount account = await _main.AuthService.LoginElyByAsync();
            _main.ActivateStoredAccount(account);
            IsAddAccountMode = false;
            SyncFromActiveAccount();
            IsStatusSuccess = true;
            StatusText = $"Аккаунт Ely.by {account.Username} подключён";
        }
        catch (OperationCanceledException)
        {
            StatusText = string.Empty;
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusText = ex.Message;
        }
        finally
        {
            IsAddingAccount = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsSaving) return;
        LauncherAccount? profile = _main.CurrentProfile;
        if (profile == null) return;

        IsSaving = true;
        IsStatusError = false;
        IsStatusSuccess = false;
        StatusText = "Сохранение...";

        try
        {
            LauncherAccount updated = profile;

            if (profile.Type == AccountType.CapeLand)
            {
                string cleanBioInput = (BioInput ?? string.Empty).Trim();
                if (cleanBioInput != updated.Bio)
                {
                    string savedBio = await _main.AuthService.UpdateBioAsync(updated, cleanBioInput);
                    updated = updated with { Bio = savedBio };
                    BioInput = savedBio;
                }

                if (_pendingNewSkinBytes != null)
                {
                    string newSkinUrl = await _main.AuthService.UploadSkinAsync(updated, _pendingNewSkinBytes);
                    updated = updated with { SkinUrl = newSkinUrl };
                    _main.UpdateProfileSkin(newSkinUrl, _pendingNewSkinBytes);
                    _pendingNewSkinBytes = null;
                }

                if (_pendingNewCapeBytes != null)
                {
                    string newCapeUrl = await _main.AuthService.UploadCapeAsync(updated, _pendingNewCapeBytes);
                    updated = updated with { CapeUrl = newCapeUrl };
                    _main.UpdateProfileCape(newCapeUrl, _pendingNewCapeBytes);
                    _pendingNewCapeBytes = null;
                }
            }
            else if (profile.Type == AccountType.Offline && _pendingNewSkinBytes != null)
            {
                await _main.AuthService.UploadSkinAsync(updated, _pendingNewSkinBytes);
                _main.UpdateProfileSkin(string.Empty, _pendingNewSkinBytes);
                _pendingNewSkinBytes = null;
            }

            _main.UpdateStoredProfile(updated);
            InspectTrigger++;
            IsStatusSuccess = true;
            StatusText = "Изменения сохранены";
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusText = ex.Message;
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void OpenElyByProfile()
    {
        int id = _main.CurrentProfile?.ElyByUserId ?? 0;
        OpenUrl(id > 0 ? $"https://ely.by/u{id}" : "https://ely.by/skins");
    }

    [RelayCommand]
    private void Logout()
    {
        _main.Logout();
        if (_main.CurrentProfile != null)
            SyncFromActiveAccount();
    }

    [RelayCommand]
    private void Close()
    {
        _main.CloseActiveModal();
    }

    protected override void OnDisposing()
    {
        _msaCts?.Cancel();
        _msaCts?.Dispose();
        _msaCts = null;
        base.OnDisposing();
    }

    private static void OpenUrl(string url)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                Process.Start(new ProcessStartInfo { FileName = "open", ArgumentList = { url }, UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo { FileName = "xdg-open", ArgumentList = { url }, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "AccountModalViewModel:OpenUrl");
        }
    }
}