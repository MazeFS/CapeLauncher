#nullable enable
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CapeLandLauncher.ViewModels.Modals;
using System;
using System.IO;

namespace CapeLandLauncher.Views.Modals;

public partial class CreateInstanceModal : UserControl
{
    public CreateInstanceModal()
    {
        InitializeComponent();
    }

    private void OnGroupChipClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is CreateInstanceViewModel vm && sender is Control { DataContext: string group })
        {
            vm.GroupName = group;
        }
    }

    private void OnSavedIconClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is CreateInstanceViewModel vm && sender is Control { DataContext: SavedIconOptionViewModel option })
        {
            vm.SelectSavedIcon(option);
        }
    }

    private async void OnPickIconClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CreateInstanceViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выберите иконку сборки",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Изображение") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp" } }
                }
            });

            if (files.Count == 0) return;

            await using var stream = await files[0].OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            vm.SetCustomIcon(ms.ToArray());
        }
        catch (Exception ex)
        {
            vm.ErrorText = ex.Message;
        }
    }
}