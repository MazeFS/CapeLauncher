using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CapeLandLauncher.ViewModels;
using CapeLandLauncher.ViewModels.Modals;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;

namespace CapeLandLauncher.Views;

public partial class MainWindow : Window
{
    private double _lastBaseScale = -1.0;

    public MainWindow()
    {
        InitializeComponent();
        TabPill.TabSelected += OnTabPillSelected;
        DataContext = Program.Services.GetRequiredService<MainViewModel>();

        LoadWindowIcon();

        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (DataContext is not MainViewModel vm) return;

        double wScale = e.NewSize.Width > 0 ? e.NewSize.Width / 1040.0 : 1.0;
        double hScale = e.NewSize.Height > 0 ? e.NewSize.Height / 650.0 : 1.0;
        double baseScale = Math.Clamp(Math.Min(wScale, hScale), 0.78, 1.55);

        if (Math.Abs(baseScale - _lastBaseScale) < 0.002) return;
        _lastBaseScale = baseScale;
        vm.SetBaseUiScale(baseScale);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && DataContext is MainViewModel { IsModalOpen: true } vm)
        {
            vm.CloseActiveModal();
            e.Handled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        TabPill.TabSelected -= OnTabPillSelected;
        base.OnClosed(e);
        if (DataContext is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private void OnTabPillSelected(object? sender, int index)
    {
        if (DataContext is not MainViewModel vm) return;
        NavigationTab tab = index switch
        {
            1 => NavigationTab.Profiles,
            2 => NavigationTab.Wardrobe,
            _ => NavigationTab.Home
        };
        vm.SwitchTab(tab);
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

    private void OnWindowPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (DataContext is not MainViewModel vm) return;

        double step = e.Delta.Y > 0 ? 0.05 : -0.05;
        double next = Math.Clamp(vm.UserZoomScale + step, 0.75, 1.45);
        if (Math.Abs(next - vm.UserZoomScale) >= 0.001)
        {
            vm.UserZoomScale = next;
        }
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
        if (DataContext is not MainViewModel { IsAuthenticated: true })
        {
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var files = e.Data.GetFiles();
        bool hasMrpack = files != null && files.Any(f =>
            f.Name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase));

        e.DragEffects = hasMrpack ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object? sender, DragEventArgs e)
    {
        try
        {
            if (DataContext is not MainViewModel { IsAuthenticated: true } vm) return;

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
        catch (Exception ex)
        {
            Log.Catch(ex, "MainWindow:OnWindowDrop");
        }
    }
}