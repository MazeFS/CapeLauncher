#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using CapeLandLauncher.Services;
using CapeLandLauncher.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;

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
            vm.CloseActiveModal();
        }
    }
}