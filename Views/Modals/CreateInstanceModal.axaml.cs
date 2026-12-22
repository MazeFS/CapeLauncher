#nullable enable
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CapeLandLauncher.ViewModels.Modals;
using System;
using System.IO;
using System.Linq;

namespace CapeLandLauncher.Views.Modals;

public partial class CreateInstanceModal : UserControl
{
    public CreateInstanceModal()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnMrpackDragOver);
        AddHandler(DragDrop.DropEvent, OnMrpackDrop);
    }

    private void OnMrpackDragOver(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        bool hasMrpack = files != null && files.Any(f =>
            f.Name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase));

        e.DragEffects = hasMrpack ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnMrpackDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not CreateInstanceViewModel vm) return;

        var mrpackFile = e.Data.GetFiles()?.FirstOrDefault(f =>
            f.Name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase));
        if (mrpackFile == null) return;

        string? localPath = mrpackFile.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localPath))
        {
            vm.ErrorText = "Не удалось получить путь к перетащенному файлу.";
            return;
        }

        e.Handled = true;
        await vm.ImportMrpackFileAsync(localPath);
    }

    private void OnModpackScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not CreateInstanceViewModel vm || sender is not ScrollViewer sv) return;
        if (sv.Extent.Height <= sv.Viewport.Height) return;

        if (sv.Offset.Y + sv.Viewport.Height >= sv.Extent.Height - 120)
        {
            _ = vm.LoadMoreModpacksAsync();
        }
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

    private async void OnPickMrpackClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CreateInstanceViewModel vm) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выберите файл сборки (.mrpack)",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Modrinth Modpack") { Patterns = new[] { "*.mrpack" } }
                }
            });

            if (files.Count == 0) return;

            string? localPath = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(localPath))
            {
                vm.ErrorText = "Не удалось получить путь к выбранному файлу.";
                return;
            }

            await vm.ImportMrpackFileAsync(localPath);
        }
        catch (Exception ex)
        {
            vm.ErrorText = ex.Message;
        }
    }
}