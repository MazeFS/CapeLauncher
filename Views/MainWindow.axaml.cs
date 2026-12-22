#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using CapeLandLauncher.Services;
using CapeLandLauncher.ViewModels;
using CapeLandLauncher.ViewModels.Modals;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;

namespace CapeLandLauncher.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = Program.Services.GetRequiredService<MainViewModel>();

        LoadWindowIcon();

        SizeChanged += (_, _) => UpdateResponsiveScale();
        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);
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
        catch (Exception ex)
        {
            Log.Catch(ex, "MainWindow:LoadWindowIcon");
        }
    }

    private void UpdateResponsiveScale()
    {
        if (DataContext is not MainViewModel vm) return;

        double wScale = Bounds.Width > 0 ? Bounds.Width / 1040.0 : 1.0;
        double hScale = Bounds.Height > 0 ? Bounds.Height / 650.0 : 1.0;
        double baseScale = Math.Clamp(Math.Min(wScale, hScale), 0.78, 1.55);

        vm.SetBaseUiScale(baseScale);
    }

    private void OnWindowPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (DataContext is not MainViewModel vm) return;

        double step = e.Delta.Y > 0 ? 0.05 : -0.05;
        vm.UserZoomScale = Math.Clamp(vm.UserZoomScale + step, 0.75, 1.45);
        e.Handled = true;
    }

    private void OnModalBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.CloseActiveModal();
        }
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        bool hasMrpack = files != null && files.Any(f =>
            f.Name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase));

        e.DragEffects = hasMrpack ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.IsAuthenticated) return;

        var mrpackFile = e.Data.GetFiles()?.FirstOrDefault(f =>
            f.Name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase));
        if (mrpackFile == null) return;

        string? localPath = mrpackFile.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localPath)) return;

        e.Handled = true;
        vm.OpenCreateInstanceModal();
        if (vm.ActiveModalViewModel is CreateInstanceViewModel createVm)
        {
            await createVm.ImportMrpackFileAsync(localPath);
        }
    }
}