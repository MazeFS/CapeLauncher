#nullable enable
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels.Pages;

public sealed partial class HomeViewModel : ViewModelBase
{
    private CancellationTokenSource? _statsCts;

    public IInstanceService InstanceService { get; }
    public IAuthService AuthService { get; }
    public MainViewModel Main { get; }

    [ObservableProperty] private string _activeInstanceName = "CapeLand";
    [ObservableProperty] private string _activeInstanceSubtitle = "26.1.2 • Fabric";
    [ObservableProperty] private Bitmap? _activeInstanceIcon;
    [ObservableProperty] private string _playButtonText = "Играть";

    [ObservableProperty] private string _statPlayTimeText = "0 мин";
    [ObservableProperty] private string _statMobsKilledText = "0";
    [ObservableProperty] private string _statBlocksPlacedText = "0";
    [ObservableProperty] private string _statBlocksBrokenText = "0";

    [ObservableProperty] private bool _isTutorialOpen;
    [ObservableProperty] private int _tutorialStep = 1;
    [ObservableProperty] private string _tutorialTitle = string.Empty;
    [ObservableProperty] private string _tutorialDescription = string.Empty;
    [ObservableProperty] private string _tutorialStepBadge = "1 / 4";
    [ObservableProperty] private string _tutorialNextButtonText = "Далее";

    public HomeViewModel(IInstanceService instanceService, IAuthService authService, MainViewModel main)
    {
        InstanceService = instanceService;
        AuthService = authService;
        Main = main;
        RefreshActiveInstanceInfo();

        if (!Main.HasCompletedTutorial)
        {
            OpenTutorial();
        }
    }

    public void RefreshActiveInstanceInfo()
    {
        InstanceConfig? inst = Main.ActiveInstance;
        if (inst == null)
        {
            ActiveInstanceName = "Нет сборки";
            ActiveInstanceSubtitle = "Создайте или выберите профиль";
            PlayButtonText = "Выбрать сборку";
            StatPlayTimeText = "0 мин";
            StatMobsKilledText = "0";
            StatBlocksPlacedText = "0";
            StatBlocksBrokenText = "0";
            ReplaceIcon(null);
            return;
        }

        ActiveInstanceName = inst.Name;
        string loaderLabel = inst.LoaderType == ModLoaderType.Vanilla
            ? "Vanilla"
            : inst.LoaderType.ToString();
        ActiveInstanceSubtitle = $"{inst.MinecraftVersion} • {loaderLabel}";

        if (inst.IsOfficialServer && !inst.IsSetupCompleted)
        {
            PlayButtonText = "Настроить и играть";
        }
        else
        {
            PlayButtonText = "Играть";
        }

        LoadInstanceIcon(inst);
        _ = RefreshInstanceStatsAsync(inst);
    }

    private async Task RefreshInstanceStatsAsync(InstanceConfig inst)
    {
        _statsCts?.Cancel();
        _statsCts?.Dispose();
        _statsCts = new CancellationTokenSource();
        CancellationToken ct = _statsCts.Token;

        try
        {
            InstanceStatsSummary stats = await Task.Run(() => Main.InstanceService.GetInstanceStats(inst), ct);
            if (ct.IsCancellationRequested) return;

            var ru = CultureInfo.GetCultureInfo("ru-RU");
            string playText = stats.PlayTimeSeconds >= 3600
                ? $"{stats.PlayTimeSeconds / 3600.0:0.0} ч"
                : $"{stats.PlayTimeSeconds / 60} мин";

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                StatPlayTimeText = playText;
                StatMobsKilledText = stats.MobsKilled.ToString("N0", ru);
                StatBlocksPlacedText = stats.BlocksPlaced.ToString("N0", ru);
                StatBlocksBrokenText = stats.BlocksBroken.ToString("N0", ru);
            });
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "HomeViewModel:LoadStats");
        }
    }

    private void LoadInstanceIcon(InstanceConfig inst)
    {
        Bitmap? nextIcon = null;
        try
        {
            string? customPath = InstanceService.ResolveCustomIconFullPath(inst);
            if (!string.IsNullOrEmpty(customPath))
            {
                using var fs = File.OpenRead(customPath);
                nextIcon = new Bitmap(fs);
            }
            else
            {
                var uri = new Uri("avares://CapeLandLauncher/Assets/logo.png");
                if (AssetLoader.Exists(uri))
                {
                    using var stream = AssetLoader.Open(uri);
                    nextIcon = new Bitmap(stream);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "HomeViewModel:LoadInstanceIcon");
            nextIcon?.Dispose();
            nextIcon = null;
        }

        ReplaceIcon(nextIcon);
    }

    private void ReplaceIcon(Bitmap? nextIcon)
    {
        var old = ActiveInstanceIcon;
        ActiveInstanceIcon = nextIcon;
        old?.Dispose();
    }

    protected override void OnDisposing()
    {
        _statsCts?.Cancel();
        _statsCts?.Dispose();
        _statsCts = null;
        ActiveInstanceIcon?.Dispose();
        ActiveInstanceIcon = null;
        base.OnDisposing();
    }

    [RelayCommand]
    private void Play()
    {
        if (Main.ActiveInstance == null)
        {
            Main.SwitchTab(NavigationTab.Profiles);
            return;
        }

        _ = Main.PlayInstanceAsync(Main.ActiveInstance);
    }

    [RelayCommand]
    private void OpenActiveInstanceManage()
    {
        if (Main.ActiveInstance != null)
        {
            Main.OpenInstanceManageModal(Main.ActiveInstance);
        }
        else
        {
            Main.SwitchTab(NavigationTab.Profiles);
        }
    }

    [RelayCommand]
    private void GoToProfiles()
    {
        Main.SwitchTab(NavigationTab.Profiles);
    }

    [RelayCommand]
    private void OpenTutorial()
    {
        TutorialStep = 1;
        ApplyTutorialStep();
        IsTutorialOpen = true;
    }

    [RelayCommand]
    private void NextTutorialStep()
    {
        if (TutorialStep >= 4)
        {
            FinishTutorial();
            return;
        }

        TutorialStep++;
        ApplyTutorialStep();
    }

    [RelayCommand]
    private void SkipTutorial()
    {
        FinishTutorial();
    }

    private void FinishTutorial()
    {
        IsTutorialOpen = false;
        Main.MarkTutorialCompleted();
    }

    private void ApplyTutorialStep()
    {
        TutorialStepBadge = $"{TutorialStep} / 4";
        TutorialNextButtonText = TutorialStep >= 4 ? "Начать!" : "Далее";

        switch (TutorialStep)
        {
            case 1:
                TutorialTitle = "Единый аккаунт и 3D-гардероб";
                TutorialDescription =
                    "Ваш скин и плащ синхронизируются с сайтом capeland.ru. Во вкладке «Гардероб» вы можете листать общий каталог скинов, примерять их на 3D-модели в реальном времени и надевать в один клик.";
                break;
            case 2:
                TutorialTitle = "Официальный сервер CapeLand";
                TutorialDescription =
                    "Сборка «CapeLand» всегда закреплена в ваших профилях. При первом запуске лаунчер спросит, какие дополнительные моды, шейдеры и ресурс-паки установить, а защита CapeGuard и скин-мод обновятся сами.";
                break;
            case 3:
                TutorialTitle = "Свои сборки и Modrinth";
                TutorialDescription =
                    "Во вкладке «Профили» можно создать любую свою сборку (Vanilla, Fabric, Quilt, NeoForge или Forge), загрузить ей свою иконку, разложить по группам и в один клик устанавливать моды, шейдеры и текстуры с Modrinth.";
                break;
            default:
                TutorialTitle = "Готово к запуску";
                TutorialDescription =
                    "Текущая сборка и новости отображаются слева снизу, а ваша игровая статистика (время, мобы, блоки) — справа. Нажмите на карточку сборки для её настройки или жмите «Играть»!";
                break;
        }
    }
}