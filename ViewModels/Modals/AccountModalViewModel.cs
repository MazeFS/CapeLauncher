#nullable enable
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class AccountModalViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private byte[]? _pendingNewSkinBytes;
    private byte[]? _pendingNewCapeBytes;

    public string Username => _main.PlayerUsername;
    public string Rank => _main.PlayerRank;

    [ObservableProperty] private string _bioInput;
    [ObservableProperty] private byte[]? _previewSkinBytes;
    [ObservableProperty] private byte[]? _previewCapeBytes;
    [ObservableProperty] private int _inspectTrigger;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _statusColor = "#A1A1AA";
    [ObservableProperty] private bool _isSaving;

    public AccountModalViewModel(MainViewModel main)
    {
        _main = main;
        _bioInput = main.CurrentProfile?.Bio ?? string.Empty;
        _previewSkinBytes = main.PlayerSkinBytes;
        _previewCapeBytes = main.PlayerCapeBytes;
    }

    public void StagePreviewSkin(byte[] pngBytes)
    {
        AuthService.ValidateSkinPng(pngBytes);
        _pendingNewSkinBytes = pngBytes;
        PreviewSkinBytes = pngBytes;
        InspectTrigger++;
        StatusText = "Скин выбран. Нажмите галочку для сохранения.";
        StatusColor = "#D4D4D8";
    }

    public void StagePreviewCape(byte[] pngBytes)
    {
        AuthService.ValidateCapePng(pngBytes);
        _pendingNewCapeBytes = pngBytes;
        PreviewCapeBytes = pngBytes;
        InspectTrigger++;
        StatusText = "Плащ выбран. Нажмите галочку для сохранения.";
        StatusColor = "#D4D4D8";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        UserProfile? profile = _main.CurrentProfile;
        if (profile == null) return;

        IsSaving = true;
        StatusText = "Сохранение...";
        StatusColor = "#A1A1AA";

        try
        {
            UserProfile updated = profile;

            if (BioInput.Trim() != updated.Bio)
            {
                string savedBio = await _main.AuthService.UpdateBioAsync(updated, BioInput);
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

            _main.UpdateStoredProfile(updated);
            InspectTrigger++;
            StatusText = "Изменения сохранены";
            StatusColor = "#E4E4E7";
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            StatusColor = "#F87171";
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Logout()
    {
        _main.Logout();
    }

    [RelayCommand]
    private void Close()
    {
        _main.CloseActiveModal();
    }
}