#nullable enable
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CapeLandLauncher.ViewModels.Modals;
using System;
using System.IO;

namespace CapeLandLauncher.Views.Modals;

public partial class InstanceManageModal : UserControl
{
    public InstanceManageModal()
    {
        InitializeComponent();
    }

    private void OnTabClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is InstanceManageViewModel vm &&
            sender is Control { Tag: string rawIndex } &&
            int.TryParse(rawIndex, out int index))
        {
            vm.SelectedTabIndex = index;
        }
    }

    private void OnSavedIconClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is InstanceManageViewModel vm && sender is Control { DataContext: SavedIconOptionViewModel option })
        {
            vm.SelectSavedIcon(option);
        }
    }

    private void OnModScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not InstanceManageViewModel vm || sender is not ScrollViewer sv) return;
        if (sv.Extent.Height <= sv.Viewport.Height) return;

        if (sv.Offset.Y + sv.Viewport.Height >= sv.Extent.Height - 120)
        {
            _ = vm.LoadMoreResultsAsync();
        }
    }
    private async void OnShareMrpackClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not InstanceManageViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        try
        {
            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Поделиться сборкой (.mrpack)",
                SuggestedFileName = $"{vm.Instance.Id}.mrpack",
                DefaultExtension = "mrpack",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("Modrinth Modpack") { Patterns = new[] { "*.mrpack" } }
                }
            });

            if (file == null) return;

            string? localPath = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(localPath))
            {
                vm.StatusMessage = "Не удалось получить путь сохранения.";
                vm.StatusColor = "#F87171";
                return;
            }

            await vm.ExportToMrpackAsync(localPath);
        }
        catch (Exception ex)
        {
            vm.StatusMessage = ex.Message;
            vm.StatusColor = "#F87171";
        }
    }
    private async void OnPickIconClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not InstanceManageViewModel vm) return;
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
            vm.StatusMessage = ex.Message;
            vm.StatusColor = "#F87171";
        }
    }
}