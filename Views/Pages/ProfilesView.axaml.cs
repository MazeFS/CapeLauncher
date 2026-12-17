#nullable enable
using Avalonia.Controls;
using Avalonia.Input;
using CapeLandLauncher.ViewModels.Pages;

namespace CapeLandLauncher.Views.Pages;

public partial class ProfilesView : UserControl
{
    public ProfilesView()
    {
        InitializeComponent();
    }

    private void OnTilePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ProfileTileViewModel tile })
        {
            tile.SelectCommand.Execute(null);
        }
    }
}