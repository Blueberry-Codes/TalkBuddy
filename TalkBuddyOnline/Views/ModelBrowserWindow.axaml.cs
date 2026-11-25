using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;
using TalkBuddyOnline.Models;

namespace TalkBuddyOnline.Views;

public partial class ModelBrowserWindow : Window
{
    private const string HfUrl      = "https://huggingface.co/models?library=gguf&sort=trending";
    private const string CivitaiUrl = "https://civitai.com/models";

    private List<BrowserFavorite>       _favorites = new();
    private bool                         _watchlistOpen;
    private bool                         _browserReady;
    private CancellationTokenSource?     _blockBannerCts;
    private CancellationTokenSource?     _clearAllResetCts;
    private bool                         _clearAllPending;

    public ModelBrowserWindow()
    {
        InitializeComponent();
        Opened  += OnOpened;
        Closing += (_, _) =>
        {
            _blockBannerCts?.Cancel();
            _blockBannerCts?.Dispose();
            _clearAllResetCts?.Cancel();
            _clearAllResetCts?.Dispose();
            Browser.UrlChanged        -= OnUrlChanged;
            Browser.TitleChanged      -= OnTitleChanged;
            Browser.NavStateChanged   -= OnNavStateChanged;
            Browser.DownloadRequested -= OnDownloadRequested;
            Browser.NavigationBlocked -= OnNavigationBlocked;
        };
    }

    // ── Startup ───────────────────────────────────────────────────────────────

    private void OnOpened(object? sender, EventArgs e)
    {
        _favorites = BrowserFavoritesStore.Load();

        if (IsWebView2Available())
        {
            NotInstalledPanel.IsVisible = false;
            BrowserGrid.IsVisible       = true;

            Browser.UrlChanged        += OnUrlChanged;
            Browser.TitleChanged      += OnTitleChanged;
            Browser.NavStateChanged   += OnNavStateChanged;
            Browser.DownloadRequested += OnDownloadRequested;
            Browser.NavigationBlocked += OnNavigationBlocked;

            Browser.Navigate(HfUrl);
            StatusLabel.Text = "Loading HuggingFace…";
        }
        else
        {
            StatusLabel.Text = "The browser part of Windows (WebView2) is missing, so browsing is unavailable.";
        }

        RefreshWatchlistPanel();
    }

    private static bool IsWebView2Available()
    {
        try   { CoreWebView2Environment.GetAvailableBrowserVersionString(); return true; }
        catch { return false; }
    }

    // ── WebView2 events ───────────────────────────────────────────────────────

    private void OnUrlChanged(object? sender, string url)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UrlBar.Text       = url;
            var isReal = !url.StartsWith("about:", StringComparison.OrdinalIgnoreCase);
            NavProgress.IsVisible = _browserReady && isReal;
            SaveBtn.IsEnabled     = _browserReady && isReal;
            StatusLabel.Text      = url;
        });
    }

    private void OnTitleChanged(object? sender, string title)
    {
        Dispatcher.UIThread.Post(() =>
            Title = string.IsNullOrEmpty(title) ? "Model browser" : $"Model browser: {title}");
    }

    private void OnNavStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _browserReady         = true;
            NavProgress.IsVisible = false;
            BackBtn.IsEnabled     = Browser.CanGoBack;
            FwdBtn.IsEnabled      = Browser.CanGoForward;
            SaveBtn.IsEnabled     = !Browser.CurrentUrl
                .StartsWith("about:", StringComparison.OrdinalIgnoreCase);
        });
    }

    private async void OnDownloadRequested(object? sender, string url)
    {
        TalkBuddyOnline.Controls.WebView2Host.Trace($"download requested {url}");
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Its own window, so you can keep browsing (or close the browser) while it downloads.
                ModelDownloaderWindow.Open(url);
                StatusLabel.Text = "Downloading in its own window. You can keep browsing.";
            });
        }
        catch (Exception ex)
        {
            TalkBuddyOnline.Controls.WebView2Host.Trace($"downloader failed: {ex}");
            StatusLabel.Text = "Couldn't open the downloader: " + ex.Message;
        }
    }

    private void OnNavigationBlocked(object? sender, string url)
    {
        Dispatcher.UIThread.Post(() =>
        {
            BlockedBanner.IsVisible = true;
            StatusLabel.Text = $"Stopped a link outside Hugging Face and Civitai: {Truncate(url, 60)}";
            _blockBannerCts?.Cancel();
            _blockBannerCts?.Dispose();
            _blockBannerCts = new CancellationTokenSource();
            var cts = _blockBannerCts;
            _ = Task.Delay(5000, cts.Token).ContinueWith(
                _ => Dispatcher.UIThread.Post(() => BlockedBanner.IsVisible = false),
                TaskContinuationOptions.OnlyOnRanToCompletion);
        });
    }

    private void DismissBlockedBanner_Click(object? sender, RoutedEventArgs e)
    {
        _blockBannerCts?.Cancel();
        BlockedBanner.IsVisible = false;
    }

    // ── Toolbar buttons ───────────────────────────────────────────────────────

    private void BackBtn_Click(object? sender, RoutedEventArgs e)    => Browser.GoBack();
    private void FwdBtn_Click(object? sender, RoutedEventArgs e)     => Browser.GoForward();
    private void HfBtn_Click(object? sender, RoutedEventArgs e)      => Browser.Navigate(HfUrl);
    private void CivitaiBtn_Click(object? sender, RoutedEventArgs e) => Browser.Navigate(CivitaiUrl);

    private void SaveBtn_Click(object? sender, RoutedEventArgs e)
    {
        var url   = Browser.CurrentUrl;
        var title = Browser.CurrentTitle;
        if (string.IsNullOrEmpty(url) || url.StartsWith("about:")) return;

        if (_favorites.Exists(f => f.Url.Equals(url, StringComparison.OrdinalIgnoreCase)))
        {
            StatusLabel.Text = "Already in watchlist.";
            return;
        }

        _favorites.Add(new BrowserFavorite
        {
            Title = string.IsNullOrEmpty(title) ? Truncate(url, 60) : title,
            Url   = url,
        });
        BrowserFavoritesStore.Save(_favorites);
        RefreshWatchlistPanel();

        if (!_watchlistOpen) OpenWatchlist();
        StatusLabel.Text = "Saved to watchlist.";
    }

    private void WatchlistToggleBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_watchlistOpen) CloseWatchlist(); else OpenWatchlist();
    }

    // ── Not-installed fallback ────────────────────────────────────────────────

    private void GetWebView2Btn_Click(object? sender, RoutedEventArgs e)
        => Process.Start(new ProcessStartInfo(
            "https://developer.microsoft.com/en-us/microsoft-edge/webview2/")
            { UseShellExecute = true });

    private void FallbackBtn_Click(object? sender, RoutedEventArgs e) => ModelDownloaderWindow.Open();

    // ── Watchlist panel ───────────────────────────────────────────────────────

    private void OpenWatchlist()
    {
        _watchlistOpen = true;
        WatchlistPanel.IsVisible = true;
        BrowserGrid.ColumnDefinitions[1].Width = new GridLength(260);
        WatchlistToggleBtn.Content = "Hide watchlist";
    }

    private void CloseWatchlist()
    {
        _watchlistOpen = false;
        WatchlistPanel.IsVisible = false;
        BrowserGrid.ColumnDefinitions[1].Width = new GridLength(0);
        WatchlistToggleBtn.Content = "Watchlist";
    }

    private void RefreshWatchlistPanel()
    {
        WatchlistStack.Children.Clear();

        var isEmpty = _favorites.Count == 0;
        WatchlistEmpty.IsVisible = isEmpty;
        ClearAllBtn.IsVisible    = !isEmpty;
        WatchlistCount.Text      = isEmpty ? "0 saved" : $"{_favorites.Count} saved";
        WatchlistToggleBtn.Content = _watchlistOpen ? "Hide watchlist" : "Watchlist";

        foreach (var fav in _favorites)
        {
            var capture = fav; // closure capture

            var row = new Grid { Margin = new Thickness(6, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            var titleBlock = new TextBlock
            {
                Text              = capture.Title,
                FontSize          = 12.5,
                TextTrimming      = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin            = new Thickness(4, 4, 6, 4),
            };
            if (Application.Current!.Resources.TryGetResource("TextPrimary", null, out var res) && res is IBrush brush)
                titleBlock.Foreground = brush;
            ToolTip.SetTip(titleBlock, capture.Url);

            var ghost = this.FindResource("HearthGhost") as Avalonia.Styling.ControlTheme;
            Control Icon(string key) => new TalkBuddy.Controls.HearthIcon
            {
                Data = this.FindResource(key) as Geometry, Size = 12,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var goBtn = new Button
            {
                Content           = Icon("IconPlay"),
                Theme             = ghost,
                Width             = 28,
                Height            = 28,
                Padding           = new Thickness(0),
                Margin            = new Thickness(0, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(goBtn, $"Go to: {capture.Title}");
            goBtn.Click += (_, _) =>
            {
                if (_browserReady) Browser.Navigate(capture.Url);
                StatusLabel.Text = $"Navigating to {capture.Title}…";
            };

            var removeBtn = new Button
            {
                Content           = Icon("IconX"),
                Theme             = ghost,
                Width             = 28,
                Height            = 28,
                Padding           = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(removeBtn, "Remove from watchlist");
            removeBtn.Click += (_, _) =>
            {
                _favorites.Remove(capture);
                BrowserFavoritesStore.Save(_favorites);
                RefreshWatchlistPanel();
                StatusLabel.Text = "Removed from watchlist.";
            };

            Grid.SetColumn(titleBlock, 0);
            Grid.SetColumn(goBtn,      1);
            Grid.SetColumn(removeBtn,  2);
            row.Children.Add(titleBlock);
            row.Children.Add(goBtn);
            row.Children.Add(removeBtn);

            WatchlistStack.Children.Add(row);
        }
    }

    private void ClearAllBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!_clearAllPending)
        {
            _clearAllPending    = true;
            ClearAllBtn.Content = "Tap again to confirm";
            _clearAllResetCts?.Cancel();
            _clearAllResetCts?.Dispose();
            _clearAllResetCts = new CancellationTokenSource();
            var cts = _clearAllResetCts;
            _ = Task.Delay(3000, cts.Token).ContinueWith(
                _ => Dispatcher.UIThread.Post(() =>
                {
                    _clearAllPending    = false;
                    ClearAllBtn.Content = "Clear all";
                }),
                TaskContinuationOptions.OnlyOnRanToCompletion);
            return;
        }
        _clearAllResetCts?.Cancel();
        _clearAllResetCts?.Dispose();
        _clearAllResetCts   = null;
        _clearAllPending    = false;
        ClearAllBtn.Content = "Clear all";
        _favorites.Clear();
        BrowserFavoritesStore.Save(_favorites);
        RefreshWatchlistPanel();
        StatusLabel.Text = "Watchlist cleared.";
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max] + "…";
}
