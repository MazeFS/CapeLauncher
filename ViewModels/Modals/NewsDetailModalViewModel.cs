#nullable enable
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class NewsDetailModalViewModel : ViewModelBase
{
    public MainViewModel Main { get; }

    public string Title => Main.NewsTitle;
    public Bitmap? Banner => Main.NewsBannerBitmap;
    public bool HasBanner => Main.HasNewsBanner;

    [ObservableProperty] private string _markdownContent = string.Empty;
    [ObservableProperty] private bool _isLoading = true;

    public NewsDetailModalViewModel(MainViewModel main)
    {
        Main = main;
        _ = LoadContentAsync();
    }

    private async Task LoadContentAsync()
    {
        IsLoading = true;
        try
        {
            string md = await Main.LoadNewsMarkdownAsync();
            await Dispatcher.UIThread.InvokeAsync(() => MarkdownContent = md);
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsLoading = false);
        }
    }

    [RelayCommand]
    private void Close()
    {
        Main.CloseActiveModal();
    }
}