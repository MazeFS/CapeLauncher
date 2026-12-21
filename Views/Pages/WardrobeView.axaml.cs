#nullable enable
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CapeLandLauncher.ViewModels.Pages;

namespace CapeLandLauncher.Views.Pages;

public partial class WardrobeView : UserControl
{
    public WardrobeView()
    {
        InitializeComponent();
    }

    private void OnItemCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is WardrobeViewModel vm && sender is Control { DataContext: WardrobeItemViewModel item })
        {
            vm.PreviewItemCommand.Execute(item);
        }
    }

    private void OnItemEquipClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is WardrobeViewModel vm && sender is Control { DataContext: WardrobeItemViewModel item })
        {
            vm.EquipItemCommand.Execute(item);
        }
    }
    private void OnItemLikeClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is WardrobeViewModel vm && sender is Control { DataContext: WardrobeItemViewModel item })
        {
            vm.ToggleLikeCommand.Execute(item);
        }
    }
}