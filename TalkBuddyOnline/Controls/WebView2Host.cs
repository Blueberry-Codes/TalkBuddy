using System;
using System.Drawing;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform;
using Microsoft.Web.WebView2.Core;

namespace TalkBuddyOnline.Controls;

/// <summary>
/// Hosts a WebView2 instance inside an Avalonia window via NativeControlHost.
/// Restricted to HuggingFace, Civitai, and their auth providers.
/// Downloads are intercepted and surfaced via DownloadRequested.
/// </summary>
public class WebView2Host : NativeControlHost
{
    private CoreWebView2Controller? _controller;
    private string  _pendingUrl  = "about:blank";
    private bool    _ready;

    // Allowed navigation hosts: everything else is cancelled
    private static readonly string[] AllowedHosts =
    {
        "huggingface.co",
        "civitai.com",
        "github.com",          // HuggingFace GitHub OAuth login
        "accounts.google.com", // Google OAuth login
    };

    // ── Public surface ────────────────────────────────────────────────────────

    public event EventHandler<string>? UrlChanged;
    public event EventHandler<string>? TitleChanged;
    public event EventHandler?         NavStateChanged;
    public event EventHandler<string>? DownloadRequested;  // url of intercepted download
    public event EventHandler<string>? NavigationBlocked;  // blocked destination url

    public bool   CanGoBack    => _controller?.CoreWebView2.CanGoBack    ?? false;
    public bool   CanGoForward => _controller?.CoreWebView2.CanGoForward ?? false;
    public string CurrentUrl   => _controller?.CoreWebView2.Source ?? _pendingUrl;
    public string CurrentTitle => _controller?.CoreWebView2.DocumentTitle ?? "";

    public void Navigate(string url)
    {
        if (_ready && _controller != null)
            _controller.CoreWebView2.Navigate(url);
        else
            _pendingUrl = url;
    }

    public void GoBack()    => _controller?.CoreWebView2.GoBack();
    public void GoForward() => _controller?.CoreWebView2.GoForward();

    // ── NativeControlHost lifecycle ───────────────────────────────────────────

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        _ = InitAsync(handle.Handle);
        return handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (_controller != null)
        {
            _controller.CoreWebView2.NavigationStarting   -= OnNavigationStarting;
            _controller.CoreWebView2.DocumentTitleChanged -= OnTitleChanged;
            _controller.CoreWebView2.NavigationCompleted  -= OnNavigationCompleted;
            _controller.CoreWebView2.DownloadStarting     -= OnDownloadStarting;
            _controller.CoreWebView2.NewWindowRequested   -= OnNewWindowRequested;
            _controller.Close();
            _controller = null;
        }
        base.DestroyNativeControlCore(control);
    }

    protected override void OnSizeChanged(Avalonia.Controls.SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ApplyBounds(e.NewSize.Width, e.NewSize.Height);
    }

    // ── Initialization ────────────────────────────────────────────────────────

    private async Task InitAsync(IntPtr hwnd)
    {
        try
        {
            var dataFolder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Browser");
            var env = await CoreWebView2Environment.CreateAsync(null, dataFolder);
            _controller = await env.CreateCoreWebView2ControllerAsync(hwnd);

            _controller.CoreWebView2.Settings.IsStatusBarEnabled           = false;
            _controller.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            // Web pages get no way to talk to the helper (nothing is exposed today; this keeps it so)
            _controller.CoreWebView2.Settings.AreHostObjectsAllowed = false;
            _controller.CoreWebView2.Settings.IsWebMessageEnabled   = false;

            _controller.CoreWebView2.NavigationStarting   += OnNavigationStarting;
            _controller.CoreWebView2.DocumentTitleChanged += OnTitleChanged;
            _controller.CoreWebView2.NavigationCompleted  += OnNavigationCompleted;
            _controller.CoreWebView2.DownloadStarting     += OnDownloadStarting;
            _controller.CoreWebView2.NewWindowRequested   += OnNewWindowRequested;

            ApplyBounds(Bounds.Width, Bounds.Height);
            _controller.IsVisible = true;

            _ready = true;
            _controller.CoreWebView2.Navigate(_pendingUrl);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WebView2Host init failed: {ex.Message}");
        }
    }

    private void ApplyBounds(double logicalW, double logicalH)
    {
        if (_controller == null) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        _controller.Bounds = new Rectangle(
            0, 0,
            Math.Max(1, (int)(logicalW * scale)),
            Math.Max(1, (int)(logicalH * scale)));
    }

    // ── WebView2 event handlers ───────────────────────────────────────────────

    /// <summary>Browser events, for diagnosing downloads (%AppData%\TalkBuddyrowser.log, last 200 KB).</summary>
    internal static void Trace(string line)
    {
        try
        {
            var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "browser.log");
            if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 200_000) System.IO.File.Delete(path);
            // Signed download links carry tokens after "?": never written down
            line = System.Text.RegularExpressions.Regex.Replace(line, @"(https?://[^\s?#]+)[?#][^\s]*", "$1?…");
            System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        Trace($"nav start redirected={e.IsRedirected} user={e.IsUserInitiated} {e.Uri}");
        // A model download link goes straight to our downloader. Following it here would redirect to
        // the sites' file servers (Hugging Face sends downloads to *.hf.co), which the browsing
        // allowlist rightly blocks, so the download would never start.
        if (IsModelDownloadLink(e.Uri))
        {
            e.Cancel = true;
            DownloadRequested?.Invoke(this, e.Uri);
            return;
        }
        if (!IsAllowedHost(e.Uri))
        {
            e.Cancel = true;
            NavigationBlocked?.Invoke(this, e.Uri);
            return;
        }
        UrlChanged?.Invoke(this, e.Uri);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        Trace($"new window {e.Uri}");
        // Never open a second window (it would bypass the allowlist); reuse this view if allowed
        e.Handled = true;
        if (IsModelDownloadLink(e.Uri))
            DownloadRequested?.Invoke(this, e.Uri);
        else if (IsAllowedHost(e.Uri))
            _controller?.CoreWebView2.Navigate(e.Uri);
        else
            NavigationBlocked?.Invoke(this, e.Uri);
    }

    private void OnTitleChanged(object? sender, object? e)
        => TitleChanged?.Invoke(this, _controller?.CoreWebView2.DocumentTitle ?? "");

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        UrlChanged?.Invoke(this, _controller?.CoreWebView2.Source ?? "");
        NavStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        Trace($"download starting {e.DownloadOperation.Uri}");
        // Always cancel WebView2's own download; hand the URL to our downloader
        e.Cancel = true;
        DownloadRequested?.Invoke(this, e.DownloadOperation.Uri);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Hugging Face file links (".../resolve/..." and its *.hf.co file servers) and Civitai's "/api/download/..." links.</summary>
    private static bool IsModelDownloadLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath;
        if (host is "huggingface.co" or "www.huggingface.co")
            return path.Contains("/resolve/", StringComparison.Ordinal);
        // Hugging Face's own download button now fetches a signed link on its file servers
        // (e.g. us.aws.cdn.hf.co, cas-bridge.xethub.hf.co) and goes there directly.
        if (host.EndsWith(".hf.co", StringComparison.Ordinal))
            return true;
        if (host is "civitai.com" or "www.civitai.com")
            return path.StartsWith("/api/download/", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    private static bool IsAllowedHost(string url)
    {
        if (string.Equals(url, "about:blank", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps) return false;
        var host = uri.Host.ToLowerInvariant();
        foreach (var allowed in AllowedHosts)
            if (host == allowed || host.EndsWith("." + allowed, StringComparison.Ordinal))
                return true;
        return false;
    }
}
