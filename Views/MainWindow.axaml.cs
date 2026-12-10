#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using CapeLandLauncher.ViewModels;
using System;
using System.IO;
using System.Threading.Tasks;

namespace CapeLandLauncher.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();

        LoadWindowIcon();

        SizeChanged += (_, _) => UpdateResponsiveScale();
        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);
    }

    private void LoadWindowIcon()
    {
        try
        {
            var iconUri = new Uri("avares://CapeLandLauncher/Assets/logo.png");
            if (AssetLoader.Exists(iconUri))
            {
                using var stream = AssetLoader.Open(iconUri);
                Icon = new WindowIcon(stream);
            }
        }
        catch { }
    }

    private void UpdateResponsiveScale()
    {
        if (DataContext is not MainViewModel vm) return;

        double wScale = Bounds.Width > 0 ? Bounds.Width / 980.0 : 1.0;
        double hScale = Bounds.Height > 0 ? Bounds.Height / 620.0 : 1.0;
        double baseScale = Math.Clamp(Math.Min(wScale, hScale), 0.78, 1.55);

        vm.EffectiveUiScale = Math.Clamp(baseScale * vm.UserZoomScale, 0.65, 1.85);
    }

    private void OnWindowPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (DataContext is not MainViewModel vm) return;

        double step = e.Delta.Y > 0 ? 0.05 : -0.05;
        vm.UserZoomScale = Math.Clamp(vm.UserZoomScale + step, 0.75, 1.45);
        UpdateResponsiveScale();
        e.Handled = true;
    }
    private void OnModalBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.CloseProfileCommand.Execute(null);
            vm.CloseSettingsCommand.Execute(null);
        }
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
        if (DataContext is not MainViewModel vm) return;

        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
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
            vm.ProfileStatusText = ex.Message;
            vm.ProfileStatusColor = "#F87171";
        }
    }
}