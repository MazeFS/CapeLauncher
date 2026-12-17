#nullable enable
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CapeLandLauncher.ViewModels.Modals;
using System;
using System.IO;
using System.Threading.Tasks;

namespace CapeLandLauncher.Views.Modals;

public partial class AccountModal : UserControl
{
    public AccountModal()
    {
        InitializeComponent();
    }

    private async void OnPickSkinClicked(object? sender, RoutedEventArgs e)
    {
        await PickPngAndStageAsync(isCape: false);
    }

    private async void OnPickCapeClicked(object? sender, RoutedEventArgs e)
    {
        await PickPngAndStageAsync(isCape: true);
    }

    private async Task PickPngAndStageAsync(bool isCape)
    {
        if (DataContext is not AccountModalViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = isCape ? "Выберите файл плаща (.png)" : "Выберите файл скина (.png 64x64)",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("PNG Изображение") { Patterns = new[] { "*.png" } }
                }
            });

            if (files.Count == 0) return;

            await using var stream = await files[0].OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            byte[] bytes = ms.ToArray();

            if (isCape)
                vm.StagePreviewCape(bytes);
            else
                vm.StagePreviewSkin(bytes);
        }
        catch (Exception ex)
        {
            vm.StatusText = ex.Message;
            vm.StatusColor = "#F87171";
        }
    }
}