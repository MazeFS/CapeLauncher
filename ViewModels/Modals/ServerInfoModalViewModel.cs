#nullable enable
using CommunityToolkit.Mvvm.Input;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class ServerInfoModalViewModel : ViewModelBase
{
    public MainViewModel Main { get; }

    public ServerInfoModalViewModel(MainViewModel main)
    {
        Main = main;
    }

    [RelayCommand]
    private void Close()
    {
        Main.CloseActiveModal();
    }
}