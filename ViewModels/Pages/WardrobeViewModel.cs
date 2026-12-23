#nullable enable
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiaSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels.Pages;

public sealed partial class WardrobeItemViewModel : ObservableObject
{
    private readonly WardrobeViewModel _owner;

    public string Id { get; }
    public string Title { get; }
    public string Author { get; }
    public string TextureUrl { get; }
    public string? PreviewUrl { get; }
    public string ModelType { get; }
    public WardrobeCategory Category { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PriceBadgeText))]
    private int _likesCount;

    [ObservableProperty] private bool _likedByMe;
    [ObservableProperty] private Bitmap? _thumbnail;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isLiking;

    public string PriceBadgeText => LikesCount.ToString();
    public string ModelLabel => string.Equals(ModelType, "slim", StringComparison.OrdinalIgnoreCase) ? "Slim" : "Classic";
    public string ActionButtonText => "Надеть";

    public WardrobeItemViewModel(
        string id,
        string title,
        string author,
        string textureUrl,
        string? previewUrl,
        string modelType,
        WardrobeCategory category,
        int likesCount,
        bool likedByMe,
        WardrobeViewModel owner)
    {
        Id = id;
        Title = title;
        Author = author;
        TextureUrl = textureUrl;
        PreviewUrl = previewUrl;
        ModelType = modelType;
        Category = category;
        _likesCount = likesCount;
        _likedByMe = likedByMe;
        _owner = owner;
    }

    [RelayCommand]
    private void Select() => _owner.PreviewItemCommand.Execute(this);

    public void DisposeThumbnail()
    {
        var old = Thumbnail;
        Thumbnail = null;
        old?.Dispose();
    }
}

public sealed partial class WardrobeViewModel : ViewModelBase
{
    private const string BaseSiteUrl = "https://capeland.ru";
    private const int CatalogPageSize = 24;

    private readonly ConcurrentDictionary<string, byte[]> _textureCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WardrobeItemViewModel> _loadedItems = new();
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _previewCts;

    public MainViewModel Main { get; }
    public ObservableCollection<WardrobeItemViewModel> VisibleItems { get; } = new();

    [ObservableProperty] private WardrobeCategory _selectedCategory = WardrobeCategory.Skins;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _sortBy = "newest";
    [ObservableProperty] private string _modelFilter = string.Empty;
    [ObservableProperty] private int _currentPage = 1;
    [ObservableProperty] private int _totalPages = 1;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isEquipping;
    [ObservableProperty] private string _emptyStateMessage = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private bool _isStatusSuccess;

    [ObservableProperty] private byte[]? _previewSkinBytes;
    [ObservableProperty] private byte[]? _previewCapeBytes;
    [ObservableProperty] private WardrobeItemViewModel? _selectedItem;
    [ObservableProperty] private int _inspectTrigger;
    [ObservableProperty] private bool _isPreviewingCustom;

    public bool IsSkinsSelected => SelectedCategory == WardrobeCategory.Skins;
    public bool IsCapesSelected => SelectedCategory == WardrobeCategory.Capes;
    public bool IsAccessoriesSelected => SelectedCategory == WardrobeCategory.Accessories;

    public bool IsSortNewest => SortBy == "newest";
    public bool IsSortPopular => SortBy == "popular";
    public bool IsModelAll => string.IsNullOrEmpty(ModelFilter);
    public bool IsModelClassic => ModelFilter == "classic";
    public bool IsModelSlim => ModelFilter == "slim";
    public bool CanGoPrevPage => CurrentPage > 1 && !IsLoading;
    public bool CanGoNextPage => CurrentPage < TotalPages && !IsLoading;
    public bool ShowPagination => IsSkinsSelected && TotalPages > 1;
    public string PageBadgeText => $"{CurrentPage} / {TotalPages}";

    public string CategoryTitle => SelectedCategory switch
    {
        WardrobeCategory.Capes => "Каталог плащей",
        WardrobeCategory.Accessories => "Аксессуары",
        _ => "Каталог скинов"
    };

    public WardrobeViewModel(MainViewModel main)
    {
        Main = main;
        SyncFromMainTextures();
    }

    partial void OnSelectedCategoryChanged(WardrobeCategory value)
    {
        CurrentPage = 1;
        OnPropertyChanged(nameof(IsSkinsSelected));
        OnPropertyChanged(nameof(IsCapesSelected));
        OnPropertyChanged(nameof(IsAccessoriesSelected));
        OnPropertyChanged(nameof(CategoryTitle));
        OnPropertyChanged(nameof(ShowPagination));
        _ = LoadCategoryAsync();
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnSortByChanged(string value)
    {
        OnPropertyChanged(nameof(IsSortNewest));
        OnPropertyChanged(nameof(IsSortPopular));
        CurrentPage = 1;
        _ = LoadCategoryAsync();
    }

    partial void OnModelFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsModelAll));
        OnPropertyChanged(nameof(IsModelClassic));
        OnPropertyChanged(nameof(IsModelSlim));
        CurrentPage = 1;
        _ = LoadCategoryAsync();
    }

    partial void OnCurrentPageChanged(int value)
    {
        OnPropertyChanged(nameof(CanGoPrevPage));
        OnPropertyChanged(nameof(CanGoNextPage));
        OnPropertyChanged(nameof(PageBadgeText));
    }

    partial void OnTotalPagesChanged(int value)
    {
        OnPropertyChanged(nameof(CanGoPrevPage));
        OnPropertyChanged(nameof(CanGoNextPage));
        OnPropertyChanged(nameof(ShowPagination));
        OnPropertyChanged(nameof(PageBadgeText));
    }

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanGoPrevPage));
        OnPropertyChanged(nameof(CanGoNextPage));
    }

    public void SyncFromMainTextures()
    {
        if (!IsPreviewingCustom)
        {
            PreviewSkinBytes = Main.PlayerSkinBytes;
            PreviewCapeBytes = Main.PlayerCapeBytes;
        }
    }

    public void ResetForLogout()
    {
        _loadCts?.Cancel();
        _previewCts?.Cancel();
        IsPreviewingCustom = false;
        if (SelectedItem != null)
        {
            SelectedItem.IsSelected = false;
            SelectedItem = null;
        }
        PreviewSkinBytes = null;
        PreviewCapeBytes = null;
        StatusMessage = string.Empty;
        IsStatusError = false;
        IsStatusSuccess = false;
    }

    public void OnActivated()
    {
        SyncFromMainTextures();
        if (_loadedItems.Count == 0 && !IsLoading)
        {
            _ = LoadCategoryAsync();
        }
    }

    [RelayCommand]
    private void SelectCategory(WardrobeCategory category)
    {
        if (SelectedCategory == category && _loadedItems.Count > 0) return;
        SelectedCategory = category;
    }

    [RelayCommand]
    private void SelectSkinsCategory() => SelectCategory(WardrobeCategory.Skins);

    [RelayCommand]
    private void SelectCapesCategory() => SelectCategory(WardrobeCategory.Capes);

    [RelayCommand]
    private void SelectAccessoriesCategory() => SelectCategory(WardrobeCategory.Accessories);

    [RelayCommand]
    private void SetSortNewest() => SortBy = "newest";

    [RelayCommand]
    private void SetSortPopular() => SortBy = "popular";

    [RelayCommand]
    private void SetModelAll() => ModelFilter = string.Empty;

    [RelayCommand]
    private void SetModelClassic() => ModelFilter = "classic";

    [RelayCommand]
    private void SetModelSlim() => ModelFilter = "slim";

    [RelayCommand]
    private void PrevPage()
    {
        if (!CanGoPrevPage) return;
        CurrentPage--;
        _ = LoadCategoryAsync();
    }

    [RelayCommand]
    private void NextPage()
    {
        if (!CanGoNextPage) return;
        CurrentPage++;
        _ = LoadCategoryAsync();
    }

    [RelayCommand]
    private void SearchFromServer()
    {
        CurrentPage = 1;
        _ = LoadCategoryAsync();
    }

    [RelayCommand]
    private void ResetPreview()
    {
        _previewCts?.Cancel();
        IsPreviewingCustom = false;
        if (SelectedItem != null)
        {
            SelectedItem.IsSelected = false;
            SelectedItem = null;
        }
        PreviewSkinBytes = Main.PlayerSkinBytes;
        PreviewCapeBytes = Main.PlayerCapeBytes;
        StatusMessage = string.Empty;
        IsStatusError = false;
        IsStatusSuccess = false;
    }

    [RelayCommand]
    private void OpenSiteCatalog()
    {
        string url = SelectedCategory switch
        {
            WardrobeCategory.Capes => $"{BaseSiteUrl}/capes",
            WardrobeCategory.Accessories => $"{BaseSiteUrl}/shop",
            _ => $"{BaseSiteUrl}/skins.html"
        };

        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                Process.Start(new ProcessStartInfo { FileName = "open", ArgumentList = { url }, UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo { FileName = "xdg-open", ArgumentList = { url }, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "WardrobeViewModel:OpenSiteCatalog");
        }
    }

    [RelayCommand]
    public async Task LoadCategoryAsync()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        CancellationToken ct = _loadCts.Token;

        IsLoading = true;
        EmptyStateMessage = string.Empty;
        StatusMessage = string.Empty;
        IsStatusError = false;
        IsStatusSuccess = false;

        ClearLoadedItems();

        try
        {
            if (SelectedCategory != WardrobeCategory.Skins)
            {
                TotalPages = 1;
                EmptyStateMessage = SelectedCategory == WardrobeCategory.Capes
                    ? "Каталог плащей на сервере в разработке. Загрузить свой плащ можно в меню аккаунта."
                    : "Магазин аксессуаров скоро откроется на capeland.ru!";
                return;
            }

            string searchParam = string.IsNullOrWhiteSpace(SearchQuery) ? string.Empty : $"&search={Uri.EscapeDataString(SearchQuery.Trim())}";
            string modelParam = string.IsNullOrWhiteSpace(ModelFilter) ? string.Empty : $"&model={Uri.EscapeDataString(ModelFilter)}";
            string endpoint = $"{BaseSiteUrl}/api/catalog/skins?page={CurrentPage}&limit={CatalogPageSize}&sort={Uri.EscapeDataString(SortBy)}{modelParam}{searchParam}";

            string? json = await FetchAuthedJsonAsync(endpoint, ct);
            if (ct.IsCancellationRequested) return;

            if (!string.IsNullOrWhiteSpace(json))
            {
                var (parsed, totalPages) = ParseCatalogResponse(json, SelectedCategory);
                TotalPages = Math.Max(1, totalPages);
                if (CurrentPage > TotalPages) CurrentPage = TotalPages;
                _loadedItems.AddRange(parsed);
            }

            ApplyFilter();

            if (_loadedItems.Count == 0)
            {
                EmptyStateMessage = "Скины не найдены. Попробуйте изменить поисковый запрос.";
            }
            else
            {
                _ = LoadThumbnailsAsync(_loadedItems.ToList(), ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "WardrobeViewModel:LoadCategory");
            EmptyStateMessage = "Не удалось подключиться к каталогу capeland.ru.";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    private async Task PreviewItemAsync(WardrobeItemViewModel? item)
    {
        if (item == null) return;

        if (SelectedItem != null) SelectedItem.IsSelected = false;
        item.IsSelected = true;
        SelectedItem = item;

        if (string.IsNullOrWhiteSpace(item.TextureUrl))
        {
            InspectTrigger++;
            return;
        }

        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = new CancellationTokenSource();
        CancellationToken ct = _previewCts.Token;

        try
        {
            byte[]? bytes = await FetchTextureBytesAsync(item.TextureUrl, ct);
            if (bytes == null || ct.IsCancellationRequested || SelectedItem != item) return;

            IsPreviewingCustom = true;
            if (item.Category == WardrobeCategory.Skins)
            {
                PreviewSkinBytes = bytes;
            }
            else if (item.Category == WardrobeCategory.Capes)
            {
                PreviewCapeBytes = bytes;
            }

            InspectTrigger++;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "WardrobeViewModel:PreviewItem");
        }
    }

    [RelayCommand]
    private async Task ToggleLikeAsync(WardrobeItemViewModel? item)
    {
        if (item == null || item.IsLiking) return;
        if (Main.CurrentProfile == null || Main.CurrentProfile.Type != AccountType.CapeLand)
        {
            IsStatusSuccess = false;
            IsStatusError = true;
            StatusMessage = "Войдите в аккаунт CapeLand, чтобы оценивать скины.";
            return;
        }

        item.IsLiking = true;
        try
        {
            string url = $"{BaseSiteUrl}/api/catalog/skins/{Uri.EscapeDataString(item.Id)}/like";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Main.CurrentProfile.AccessToken);

            using var res = await HttpClientPool.Shared.SendAsync(req);
            string body = await res.Content.ReadAsStringAsync();

            if (!res.IsSuccessStatusCode)
            {
                string errMsg = $"Ошибка сервера (HTTP {(int)res.StatusCode})";
                try
                {
                    using var errDoc = JsonDocument.Parse(body);
                    if (errDoc.RootElement.TryGetProperty("error", out var ep))
                        errMsg = ep.GetString() ?? errMsg;
                }
                catch
                {
                }
                throw new Exception(errMsg);
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("liked", out var lk))
                item.LikedByMe = lk.GetBoolean();
            if (doc.RootElement.TryGetProperty("likes_count", out var lc) && lc.TryGetInt32(out int count))
                item.LikesCount = count;
        }
        catch (Exception ex)
        {
            IsStatusSuccess = false;
            IsStatusError = true;
            StatusMessage = ex.Message;
        }
        finally
        {
            item.IsLiking = false;
        }
    }

    [RelayCommand]
    private async Task EquipItemAsync(WardrobeItemViewModel? item)
    {
        if (item == null || IsEquipping) return;
        if (Main.CurrentProfile == null)
        {
            IsStatusSuccess = false;
            IsStatusError = true;
            StatusMessage = "Сначала выберите или создайте аккаунт.";
            return;
        }

        if (Main.CurrentProfile.Type == AccountType.Microsoft)
        {
            IsStatusSuccess = false;
            IsStatusError = true;
            StatusMessage = "Для аккаунтов Microsoft скин меняется на сайте minecraft.net.";
            return;
        }

        if (Main.CurrentProfile.Type == AccountType.ElyBy)
        {
            IsStatusSuccess = false;
            IsStatusError = true;
            StatusMessage = "Для аккаунтов Ely.by скин меняется на сайте ely.by.";
            return;
        }

        IsEquipping = true;
        IsStatusError = false;
        IsStatusSuccess = false;
        StatusMessage = "Экипировка...";

        try
        {
            byte[]? bytes = await FetchTextureBytesAsync(item.TextureUrl, CancellationToken.None);
            if (bytes == null || bytes.Length == 0)
                throw new Exception("Не удалось загрузить текстуру скина.");

            if (Main.CurrentProfile.Type == AccountType.CapeLand)
            {
                string equipUrl = $"{BaseSiteUrl}/api/catalog/skins/{Uri.EscapeDataString(item.Id)}/equip";
                using var req = new HttpRequestMessage(HttpMethod.Post, equipUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Main.CurrentProfile.AccessToken);

                using var res = await HttpClientPool.Shared.SendAsync(req);
                string resBody = await res.Content.ReadAsStringAsync();

                if (!res.IsSuccessStatusCode)
                {
                    string errMsg = $"Ошибка сервера (HTTP {(int)res.StatusCode})";
                    try
                    {
                        using var errDoc = JsonDocument.Parse(resBody);
                        if (errDoc.RootElement.TryGetProperty("error", out var ep))
                            errMsg = ep.GetString() ?? errMsg;
                    }
                    catch
                    {
                    }
                    throw new Exception(errMsg);
                }

                string? freshSkinUrl = null;
                try
                {
                    using var doc = JsonDocument.Parse(resBody);
                    freshSkinUrl = doc.RootElement.TryGetProperty("skin_url", out var sp) ? sp.GetString() : null;
                }
                catch
                {
                }

                string resolvedUrl = !string.IsNullOrWhiteSpace(freshSkinUrl)
                    ? ResolveSiteUrl(freshSkinUrl)
                    : item.TextureUrl;

                Main.UpdateProfileSkin(resolvedUrl, bytes);
            }
            else
            {
                Main.UpdateProfileSkin(string.Empty, bytes);
            }

            PreviewSkinBytes = bytes;
            IsPreviewingCustom = false;
            InspectTrigger++;
            IsStatusError = false;
            IsStatusSuccess = true;
            StatusMessage = $"Скин «{item.Title}» надет!";
        }
        catch (Exception ex)
        {
            IsStatusSuccess = false;
            IsStatusError = true;
            StatusMessage = ex.Message;
        }
        finally
        {
            IsEquipping = false;
        }
    }

    private void ApplyFilter()
    {
        VisibleItems.Clear();
        string q = SearchQuery.Trim();

        IEnumerable<WardrobeItemViewModel> filtered = string.IsNullOrEmpty(q)
            ? _loadedItems
            : _loadedItems.Where(i =>
                i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Author.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var item in filtered)
        {
            VisibleItems.Add(item);
        }
    }

    private void ClearLoadedItems()
    {
        VisibleItems.Clear();
        foreach (var old in _loadedItems)
        {
            old.DisposeThumbnail();
        }
        _loadedItems.Clear();
        SelectedItem = null;
    }

    private async Task<string?> FetchAuthedJsonAsync(string url, CancellationToken ct)
    {
        string? token = Main.CurrentProfile?.Type == AccountType.CapeLand
            ? Main.CurrentProfile.AccessToken
            : null;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(token))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var res = await HttpClientPool.Shared.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) return null;

        return await res.Content.ReadAsStringAsync(ct);
    }

    private (List<WardrobeItemViewModel> Items, int TotalPages) ParseCatalogResponse(string json, WardrobeCategory category)
    {
        var list = new List<WardrobeItemViewModel>();
        int totalPages = 1;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        JsonElement arrayElem = default;
        if (root.ValueKind == JsonValueKind.Array)
        {
            arrayElem = root;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("totalPages", out var tpProp) && tpProp.TryGetInt32(out int tpVal) && tpVal > 0)
                totalPages = tpVal;

            if (root.TryGetProperty("skins", out var sProp) && sProp.ValueKind == JsonValueKind.Array)
                arrayElem = sProp;
            else if (root.TryGetProperty("data", out var dProp) && dProp.ValueKind == JsonValueKind.Array)
                arrayElem = dProp;
        }

        if (arrayElem.ValueKind != JsonValueKind.Array) return (list, totalPages);

        foreach (var obj in arrayElem.EnumerateArray())
        {
            if (obj.ValueKind != JsonValueKind.Object) continue;

            string id = ReadAny(obj, "id") ?? Guid.NewGuid().ToString("N");
            string title = ReadStr(obj, "title") ?? "Без названия";
            string model = ReadStr(obj, "model") ?? "classic";

            string author = "CapeLand";
            if (obj.TryGetProperty("author", out var authObj) && authObj.ValueKind == JsonValueKind.Object)
                author = ReadStr(authObj, "username") ?? author;
            else if (obj.TryGetProperty("author_username", out var auProp))
                author = auProp.GetString() ?? author;

            string? texRaw = ReadStr(obj, "image_url") ??
                             ReadStr(obj, "texture_url") ??
                             ReadStr(obj, "skin_url") ??
                             ReadStr(obj, "url");

            if (string.IsNullOrWhiteSpace(texRaw)) continue;

            string textureUrl = ResolveSiteUrl(texRaw);
            int likes = obj.TryGetProperty("likes_count", out var lk) && lk.TryGetInt32(out int lkVal) ? lkVal : 0;
            bool likedByMe = obj.TryGetProperty("liked_by_me", out var lbm) && lbm.GetBoolean();

            list.Add(new WardrobeItemViewModel(id, title, author, textureUrl, textureUrl, model, category, likes, likedByMe, this));
        }

        return (list, totalPages);
    }

    private async Task LoadThumbnailsAsync(List<WardrobeItemViewModel> items, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(6);
        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync(ct);
            Bitmap? bmp = null;
            try
            {
                ct.ThrowIfCancellationRequested();
                byte[]? skinBytes = await FetchTextureBytesAsync(item.TextureUrl, ct);
                if (skinBytes == null) return;

                bmp = RenderSkinHeadThumbnail(skinBytes);
                if (bmp != null && !ct.IsCancellationRequested)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => item.Thumbnail = bmp);
                }
                else
                {
                    bmp?.Dispose();
                }
            }
            catch (OperationCanceledException)
            {
                bmp?.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "LoadThumbnailsAsync:Item");
                bmp?.Dispose();
            }
            finally
            {
                gate.Release();
            }
        });

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "LoadThumbnailsAsync:WhenAll");
        }
    }

    private async Task<byte[]?> FetchTextureBytesAsync(string url, CancellationToken ct)
    {
        if (_textureCache.TryGetValue(url, out byte[]? cached))
            return cached;

        byte[] data = await HttpClientPool.Shared.GetByteArrayAsync(url, ct);
        if (data.Length < 24) return null;

        if (_textureCache.Count > 120)
        {
            var keys = _textureCache.Keys.Take(_textureCache.Count - 80).ToArray();
            foreach (var key in keys) _textureCache.TryRemove(key, out _);
        }

        _textureCache[url] = data;
        return data;
    }

    private static Bitmap? RenderSkinHeadThumbnail(byte[] pngBytes)
    {
        try
        {
            using var skinBmp = SKBitmap.Decode(pngBytes);
            if (skinBmp == null || skinBmp.Width < 64) return null;

            float s = skinBmp.Width / 64f;
            using var surface = SKSurface.Create(new SKImageInfo(48, 48));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            using var paint = new SKPaint { IsAntialias = false };
            canvas.DrawBitmap(skinBmp, new SKRect(8 * s, 8 * s, 16 * s, 16 * s), new SKRect(0, 0, 48, 48), paint);
            if (skinBmp.Height >= skinBmp.Width)
            {
                canvas.DrawBitmap(skinBmp, new SKRect(40 * s, 8 * s, 48 * s, 16 * s), new SKRect(0, 0, 48, 48), paint);
            }

            using var img = surface.Snapshot();
            using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = encoded.AsStream();
            return new Bitmap(stream);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "RenderSkinHeadThumbnail");
            return null;
        }
    }

    private static string? ReadStr(JsonElement obj, string prop)
    {
        if (obj.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String)
            return p.GetString()?.Trim();
        return null;
    }

    private static string? ReadAny(JsonElement obj, string prop)
    {
        if (obj.TryGetProperty(prop, out var p))
        {
            if (p.ValueKind == JsonValueKind.String) return p.GetString()?.Trim();
            if (p.ValueKind == JsonValueKind.Number) return p.GetInt64().ToString();
        }
        return null;
    }

    private static string ResolveSiteUrl(string pathOrUrl) =>
        pathOrUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? pathOrUrl
            : $"{BaseSiteUrl}{(pathOrUrl.StartsWith('/') ? "" : "/")}{pathOrUrl}";

    protected override void OnDisposing()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;

        _textureCache.Clear();
        ClearLoadedItems();
        base.OnDisposing();
    }
}