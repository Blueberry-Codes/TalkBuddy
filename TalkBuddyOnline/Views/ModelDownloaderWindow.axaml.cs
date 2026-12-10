using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddyOnline.Models;

using TalkBuddyOnline.Services;

namespace TalkBuddyOnline.Views;

public partial class ModelDownloaderWindow : Window
{
    // Long timeout for headers only; content is streamed with CancellationToken
    private static readonly HttpClient _http = new(
        new HttpClientHandler { AllowAutoRedirect = false })  // redirects are followed manually and validated per hop
    {
        Timeout    = Timeout.InfiniteTimeSpan,
        DefaultRequestHeaders = { { "User-Agent", "TalkBuddy/1.0" } },
    };

    // Extensions that are never model files and should never be downloaded here
    private static readonly HashSet<string> _blockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".ps1", ".msi", ".sh", ".py",
        ".vbs", ".js", ".jar", ".com", ".scr", ".reg", ".inf", ".hta",
        ".zip", ".tar", ".gz", ".7z", ".rar",
        ".lnk", ".url", ".scf", ".vbe", ".wsf", ".jse", ".msc", ".appx", ".msix",
        ".chm", ".cpl", ".iso", ".psm1",
    };

    private static readonly HashSet<string> _modelExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gguf", ".safetensors", ".ckpt", ".bin", ".pt", ".pth",
    };

    private readonly SharedSettings     _settings;
    private readonly string?            _prefilledUrl;
    private readonly HelperFile?        _helper;     // a helper file TalkBuddy asked for: its kind is known, not guessed
    private readonly string             _beside;     // for a picture reader: the chat model it goes beside ("" when unknown)
    private string?                     _readerFor;  // set when a download starts: the model this download's reader is named after
    private bool _helperDone;                        // that helper file is in: the button closes the window
    private bool                        _isDownloading;
    private CancellationTokenSource?    _dlCts;

    public ModelDownloaderWindow() : this(null) { }

    /// <summary>
    /// Opens a downloader as its own window (not a dialog), centred, with a taskbar entry, so the
    /// window that started it stays usable and can even close while the download runs.
    /// </summary>
    public static ModelDownloaderWindow Open(string? url = null)
    {
        var win = new ModelDownloaderWindow(url) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        win.Show();
        return win;
    }

    /// <summary>
    /// Opens a downloader for a helper file TalkBuddy asked for (its Get it buttons): link, kind and folder
    /// filled in, with a line saying what it's for. Nothing starts until the person presses Download.
    /// <paramref name="cascade"/> nudges each further window down and right so they don't hide each other.
    /// </summary>
    public static ModelDownloaderWindow OpenHelper(HelperFile file, string forModel, int cascade = 0, string beside = "")
    {
        var win = new ModelDownloaderWindow(file.Url, file, forModel, beside) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        if (cascade > 0)
            win.Opened += (_, _) => win.Position = new PixelPoint(win.Position.X + 40 * cascade, win.Position.Y + 40 * cascade);
        win.Show();
        return win;
    }

    public ModelDownloaderWindow(string? prefilledUrl) : this(prefilledUrl, null, "", "") { }

    private ModelDownloaderWindow(string? prefilledUrl, HelperFile? helper, string forModel, string beside)
    {
        InitializeComponent();
        _settings     = SharedSettings.Load();
        _prefilledUrl = prefilledUrl;
        _helper       = helper;
        _beside       = helper?.Kind == HelperKind.PictureReader ? beside : "";
        if (helper is not null)
        {
            Title = $"Download {helper.Title}";
            HeadingText.Text = "Download a helper file";
            HelperNote.Text = (forModel.Length > 0 ? $"For {forModel}: the " : "The ") +
                $"{helper.Title}, which {helper.Purpose}. It's {helper.SizeText}. Press Download to get it; " +
                "TalkBuddy picks it up by itself when it's done.";
            HelperNoteBorder.IsVisible = true;
            StatusLabel.Text = "Everything is filled in. Press Download when you're ready.";
            if (helper.Kind == HelperKind.PictureReader)
            {
                HelperNote.Text = _beside.Length > 0
                    ? $"For {(forModel.Length > 0 ? forModel : Path.GetFileNameWithoutExtension(_beside))}: the {helper.Title}, which " +
                      $"{helper.Purpose}. It's {helper.SizeText}, and it's saved beside the model as {HelperFiles.ReaderNameFor(_beside)}. " +
                      "Press Download to get it; TalkBuddy picks it up by itself when it's done."
                    : $"The {helper.Title} goes beside its chat model, but TalkBuddy didn't say which model that is. " +
                      "Ask for it again from TalkBuddy's chat (show the model a picture).";
                if (_beside.Length == 0) StatusLabel.Text = "Nothing to do here.";
            }
        }
        Opened  += (_, _) =>
        {
            UpdateDestination();
            if (!string.IsNullOrEmpty(_prefilledUrl))
            {
                UrlBox.Text = _prefilledUrl;
                // TextChanged fires automatically; no need to call manually
            }
        };
        Closing += (_, _) => _dlCts?.Cancel();
    }

    // ── Destination logic ─────────────────────────────────────────────────────

    /// <summary>
    /// True while this window is getting the picture reader TalkBuddy asked for: saved beside its chat model, under its
    /// own name. A changed link or a kind the person picked makes it an ordinary download again.
    /// </summary>
    private bool GettingReader =>
        _helper is { Kind: HelperKind.PictureReader } && !_kindChosenByPerson && (UrlBox.Text?.Trim() ?? "") == _helper.Url;

    private string GetDestFolder() =>
        GettingReader ? (_beside.Length > 0 ? Path.GetDirectoryName(_beside) ?? "" : "") :
        RbChat.IsChecked    == true ? _settings.ModelsFolder       :
        RbImage.IsChecked   == true ? _settings.ImageModelsFolder  :
        RbVideo.IsChecked   == true ? _settings.VideoFolder        :   // "Video" next to the picture models
        RbStyle.IsChecked   == true ? _settings.LoraModelsFolder   :   // the styles folder the Lightbox and Video Studio read
        RbVae.IsChecked     == true ? _settings.VaeFolder          :   // TalkBuddy's VAE folder (the Lightbox reads it)
        RbEncoder.IsChecked == true ? _settings.TextEncodersFolder :
        RbUpscaler.IsChecked == true ? _settings.UpscaleFolder     :   // "Upscale" next to the picture models
        _settings.ModelsFolder;

    private string GetFolderSettingName() =>
        RbChat.IsChecked    == true ? "the chat models folder"     :
        RbImage.IsChecked   == true ? "the picture models folder"  :
        RbVideo.IsChecked   == true ? "the picture models folder (videos go next to it)" :
        RbStyle.IsChecked   == true ? "the styles (LoRA) folder"   :
        RbVae.IsChecked     == true ? "the VAE folder"             :
        RbEncoder.IsChecked == true ? "the text encoders folder"   :
        RbUpscaler.IsChecked == true ? "the upscalers folder"      :
        "the chat models folder";

    private void UpdateDestination()
    {
        var folder = GetDestFolder();
        if (string.IsNullOrWhiteSpace(folder) && GettingReader)
        {
            DestLabel.Text        = "Beside the chat model";
            DestWarning.Text      = "TalkBuddy didn't say which chat model this picture reader is for, so there's nowhere to put it.";
            DestWarning.IsVisible = true;
        }
        else if (string.IsNullOrWhiteSpace(folder))
        {
            DestLabel.Text        = "Not set yet";
            DestWarning.Text      = $"TalkBuddy doesn't have {GetFolderSettingName()} set yet. Choose one in TalkBuddy's Settings > Pictures first.";
            DestWarning.IsVisible = true;
        }
        else
        {
            DestLabel.Text        = folder;
            DestWarning.IsVisible = false;
        }
        RefreshActionBtn();
    }

    private void RefreshActionBtn()
    {
        if (_isDownloading) return;
        var url = UrlBox.Text?.Trim() ?? "";
        ActionBtn.IsEnabled = ValidateUrl(url) == null && !string.IsNullOrWhiteSpace(GetDestFolder());
    }

    private void AutoSelectTypeFromUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (_helper is not null && url == _helper.Url)
        {
            // TalkBuddy said what this file is; don't guess from its name (Qwen3-4B-Q4_K_M.gguf isn't a chat model here)
            (_helper.Kind switch
            {
                HelperKind.Vae => RbVae, HelperKind.Upscaler => RbUpscaler, HelperKind.PictureReader => RbChat, _ => RbEncoder,
            }).IsChecked = true;
            return;
        }
        string ext;
        try { ext = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant(); }
        catch { return; }

        // Picture, video and helper files are often .gguf too, so the file name decides first.
        var name = Uri.UnescapeDataString(new Uri(url).Segments[^1]).ToLowerInvariant();
        bool Has(params string[] parts) => parts.Any(name.Contains);
        if (Has("esrgan", "upscal", "4x-", "4x_", "_x4", "x4plus", "remacri", "ultrasharp", "superscale", "relayvsr"))
                                                                            RbUpscaler.IsChecked = true;
        else if (Has("vae"))                                                RbVae.IsChecked = true;
        // Styles before the model families: LoRA names usually carry their model's name too (flux_lora_..., wan21_..._lora)
        else if (Has("lora", "lycoris", "locon", "loha"))                   RbStyle.IsChecked = true;
        else if (Has("umt5", "t5xxl", "t5-xxl", "clip_l", "clip_g", "clip-l", "clip-g", "text_encoder", "text-encoder", "qwen_2.5_vl", "qwen2.5-vl", "mmdit_te"))
                                                                            RbEncoder.IsChecked = true;
        else if (Has("wan2", "wan_2", "wan-2", "ltx", "hunyuanvideo", "hunyuan_video", "-i2v", "-t2v", "ti2v", "_i2v", "_t2v"))
                                                                            RbVideo.IsChecked = true;
        else if (Has("z_image", "z-image", "zimage", "flux", "sdxl", "sd_xl", "sd3", "qwen_image", "qwen-image", "chroma", "stable-diffusion", "stable_diffusion", "pony", "illustrious"))
                                                                            RbImage.IsChecked = true;
        else if (ext == ".gguf")                                            RbChat.IsChecked = true;
        else if (ext is ".safetensors" or ".ckpt")                          RbImage.IsChecked = true;
    }

    // ── Validation ────────────────────────────────────────────────────────────

    private static string? ValidateUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "No URL.";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return "That doesn't look like a valid URL.";
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return "Only HTTPS links are allowed. Paste a link that starts with https://";
        return null;
    }

    // ── Content + network guards (pattern borrowed from DropDown) ────────────

    // Executable signatures only: deliberately NO ZIP signatures here, because .ckpt/.pt/.pth
    // are legitimately ZIP archives (torch format). No model format starts with any of these.
    private static readonly (byte[] Signature, string Description)[] _executableSignatures =
    {
        (new byte[] { 0x4D, 0x5A },             "a Windows executable (MZ/PE)"),
        (new byte[] { 0x7F, 0x45, 0x4C, 0x46 }, "a Linux executable (ELF)"),
        (new byte[] { 0xCF, 0xFA, 0xED, 0xFE }, "a macOS executable (Mach-O)"),
        (new byte[] { 0xCE, 0xFA, 0xED, 0xFE }, "a macOS executable (Mach-O)"),
        (new byte[] { 0xFE, 0xED, 0xFA, 0xCE }, "a macOS executable (Mach-O)"),
        (new byte[] { 0xFE, 0xED, 0xFA, 0xCF }, "a macOS executable (Mach-O)"),
        (new byte[] { 0x23, 0x21 },             "a script (shebang)"),
    };

    /// <summary>Checks the first bytes of the download against what the extension claims.
    /// .gguf and .safetensors get positive format verification; everything else is checked
    /// against known executable signatures: the filename is the server's claim, the bytes
    /// are the truth.</summary>
    private static void ValidateFirstBytes(string ext, byte[] header, int count)
    {
        if (ext.Equals(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            if (count < 4 || header[0] != (byte)'G' || header[1] != (byte)'G'
                          || header[2] != (byte)'U' || header[3] != (byte)'F')
                throw new InvalidOperationException(
                    "This file claims to be a GGUF model but its content doesn't start with the GGUF format marker. Download cancelled for your safety.");
            return;
        }
        if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            // A word list (tokenizer.json): text that starts with '{' (after any byte-order mark or spaces)
            int i = count >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF ? 3 : 0;
            while (i < count && header[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
            if (i >= count || header[i] != (byte)'{')
                throw new InvalidOperationException(
                    "This file claims to be a JSON file but its content isn't JSON. Download cancelled for your safety.");
            return;
        }
        if (ext.Equals(".safetensors", StringComparison.OrdinalIgnoreCase))
        {
            // Format: u64 little-endian JSON-header length, then '{'
            var headerLen = count >= 8 ? BitConverter.ToUInt64(header, 0) : 0UL;
            if (count < 9 || headerLen == 0 || headerLen > 100_000_000UL || header[8] != (byte)'{')
                throw new InvalidOperationException(
                    "This file claims to be a safetensors model but its content doesn't match the safetensors format. Download cancelled for your safety.");
            return;
        }
        foreach (var (sig, desc) in _executableSignatures)
        {
            if (count < sig.Length) continue;
            var match = true;
            for (int i = 0; i < sig.Length; i++)
                if (header[i] != sig[i]) { match = false; break; }
            if (match)
                throw new InvalidOperationException(
                    $"The downloaded content is actually {desc}, not a model file, whatever its name says. Download cancelled for your safety.");
        }
    }

    /// <summary>Blocks download hosts that resolve to loopback, private (RFC1918), or
    /// link-local addresses (incl. the 169.254.169.254 cloud metadata address). A model
    /// download should never target this machine or the local network.</summary>
    private static async Task EnsureNotInternalHostAsync(Uri uri, CancellationToken ct)
    {
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(uri.Host, out var literal)
                ? new[] { literal }
                : await Dns.GetHostAddressesAsync(uri.Host, ct);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            throw new InvalidOperationException($"Couldn't resolve the download host \"{uri.Host}\". Check the URL.");
        }

        if (addresses.Length == 0)
            throw new InvalidOperationException($"Couldn't resolve the download host \"{uri.Host}\". Check the URL.");

        foreach (var addr in addresses)
            if (IsInternalAddress(addr))
                throw new InvalidOperationException(
                    $"The download URL points at a private or local network address ({uri.Host}). Model downloads must come from the public internet.");
    }

    private static bool IsInternalAddress(IPAddress address)
    {
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || b[0] == 127
                || b[0] == 0;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true;                  // fc00::/7 unique local
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true;  // fe80::/10 link-local
        }

        return false;
    }

    /// <summary>Sends the GET and follows redirects manually (max 10), validating every hop:
    /// https only, and the host must not resolve to an internal address. Each hop is checked
    /// BEFORE it is requested. Also returns the SHA-256 Hugging Face names for the file on the way
    /// (<see cref="DownloadCheck.HuggingFaceSha256"/>), or null.</summary>
    private static async Task<(HttpResponseMessage Response, string? Sha256)> SendValidatedAsync(Uri start, CancellationToken ct)
    {
        var current = start;
        string? sha256 = null;
        for (int hop = 0; hop <= 10; hop++)
        {
            if (!current.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "The download URL redirected to an insecure (non-HTTPS) address. Aborting to protect your download.");
            await EnsureNotInternalHostAsync(current, ct);

            HttpResponseMessage response;
            using (var answer = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                answer.CancelAfter(Services.StallWatch.DefaultLimit);   // a server that never answers
                try { response = await _http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, answer.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"{current.Host} didn't answer for {Services.StallWatch.DefaultLimit.TotalSeconds:0} seconds.");
                }
            }
            sha256 = DownloadCheck.HuggingFaceSha256(current,
                response.Headers.TryGetValues("X-Linked-ETag", out var linked) ? linked : null) ?? sha256;
            var code = (int)response.StatusCode;
            if (code is >= 300 and < 400 && response.Headers.Location is { } loc)
            {
                response.Dispose();
                current = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                continue;
            }
            return (response, sha256);
        }
        throw new InvalidOperationException("The download URL redirected too many times.");
    }

    // Ensures the resolved path is inside folder (guards against Content-Disposition path traversal)
    private static bool PathIsUnderFolder(string filePath, string folder)
    {
        var normalFile   = Path.GetFullPath(filePath);
        var normalFolder = Path.GetFullPath(folder);
        if (!normalFolder.EndsWith(Path.DirectorySeparatorChar))
            normalFolder += Path.DirectorySeparatorChar;
        return normalFile.StartsWith(normalFolder, StringComparison.OrdinalIgnoreCase);
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    private void TypeChanged(object? sender, RoutedEventArgs e)
    {
        _kindChosenByPerson = true;   // their choice wins over anything found later
        UpdateDestination();
    }

    /// <summary>True once the person picks the kind themselves; then a finished file is never moved.</summary>
    private bool _kindChosenByPerson;

    /// <summary>
    /// True when a .safetensors file is a style (LoRA): its parts are named lora_* (kohya, PEFT lora_A/B, LyCORIS).
    /// Read from the header only. Never throws.
    /// </summary>
    internal static bool IsLoraFile(string path)
    {
        try
        {
            if (!path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)) return false;
            using var fs = File.OpenRead(path);
            var lenBytes = new byte[8];
            if (fs.Read(lenBytes, 0, 8) != 8) return false;
            var len = BitConverter.ToUInt64(lenBytes, 0);
            if (len == 0 || len > 64UL * 1024 * 1024) return false;
            var json = new byte[(int)len];
            int read = 0;
            while (read < json.Length && fs.Read(json, read, json.Length - read) is > 0 and var n) read += n;
            using var doc = System.Text.Json.JsonDocument.Parse(json.AsMemory(0, read));
            int lora = 0, all = 0;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Name == "__metadata__") continue;
                all++;
                if (p.Name.Contains("lora", StringComparison.OrdinalIgnoreCase)) lora++;
            }
            return all > 0 && lora * 2 >= all;   // most parts: a model with a LoRA baked in isn't a style
        }
        catch { return false; }
    }

    /// <summary>
    /// A link that didn't say what it was (Civitai's never do) can turn out to be a style: then it goes to the styles
    /// folder, unless the person chose the kind. Returns where the file ended up.
    /// </summary>
    private string PutStyleWhereItBelongs(string saved)
    {
        if (_kindChosenByPerson || _helper is not null || RbStyle.IsChecked == true || !IsLoraFile(saved)) return saved;
        var styles = _settings.LoraModelsFolder;
        if (string.IsNullOrWhiteSpace(styles))
        {
            ShowLog("This is a style (LoRA). Choose a styles folder in TalkBuddy's Settings > Pictures > Extras, then move it there.");
            return saved;
        }
        try
        {
            Directory.CreateDirectory(styles);
            var target = Path.Combine(styles, Path.GetFileName(saved));
            if (File.Exists(target))
            {
                ShowLog($"This is a style (LoRA), and your styles folder already has a file called {Path.GetFileName(saved)}, so it stayed in {Path.GetDirectoryName(saved)}.");
                return saved;
            }
            File.Move(saved, target);
            RbStyle.IsChecked = true;
            UpdateDestination();
            ShowLog($"This is a style (LoRA), so it went to your styles folder: {styles}");
            return target;
        }
        catch (Exception ex)
        {
            ShowLog($"This is a style (LoRA), but it couldn't be moved to your styles folder ({ex.Message}). Move it there yourself.");
            return saved;
        }
    }

    private void UrlBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var url = UrlBox.Text?.Trim() ?? "";

        // Show HTTPS warning for http:// (only http, not file:// or other schemes: those get blocked at download)
        HttpWarning.IsVisible = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

        // Show pickle warning for pickle-based torch formats: .ckpt, .pt, .pth, and .bin can
        // all execute code when loaded by torch-based tools; lets the user make an informed choice
        CkptWarning.IsVisible = url.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase)
                             || url.EndsWith(".pt",   StringComparison.OrdinalIgnoreCase)
                             || url.EndsWith(".pth",  StringComparison.OrdinalIgnoreCase)
                             || url.EndsWith(".bin",  StringComparison.OrdinalIgnoreCase);

        AutoSelectTypeFromUrl(url); // may flip radio button
        UpdateDestination();        // updates dest label + RefreshActionBtn, exactly once
    }

    private async void PasteBtn_Click(object? sender, RoutedEventArgs e)
    {
        var text = await Clipboard!.TryGetTextAsync();
        if (!string.IsNullOrWhiteSpace(text))
            UrlBox.Text = text.Trim();
    }

    private async void ActionBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _dlCts?.Cancel();
            return;
        }
        if (_helperDone) { Close(); return; }

        var url = UrlBox.Text?.Trim() ?? "";
        var urlError = ValidateUrl(url);
        if (urlError != null) { SetStatus(urlError); return; }

        var folder = GetDestFolder();
        if (string.IsNullOrWhiteSpace(folder)) { SetStatus("Choose the destination folder in TalkBuddy's Settings first."); return; }

        await DownloadAsync(url, folder);
    }

    // ── Download ──────────────────────────────────────────────────────────────

    private async Task DownloadAsync(string url, string folder)
    {
        _isDownloading = true;
        _readerFor = GettingReader && _beside.Length > 0 ? _beside : null;   // decided once, before anything arrives
        _dlCts         = new CancellationTokenSource();
        var ct = _dlCts.Token;

        SetDownloadingState(true);
        string? destPath = null;   // the file being written right now; only that is deleted on failure
        void Track(string? path) => destPath = path;
        try
        {
            var plan = SplitParts.From(url);
            if (plan is null)
            {
                var saved = PutStyleWhereItBelongs(await DownloadOneAsync(url, folder, null, checkHeader: true, Track, ct));
                folder = Path.GetDirectoryName(saved) ?? folder;
                // A part of a split model fetched by a link the other parts can't be worked out from.
                if (SplitParts.FromFileName(Path.GetFileName(saved)) is { } piece)
                    ShowLog($"This is part {piece.Part} of {piece.Count} of one model. Download the other parts from the same page " +
                            "into the same folder" + (piece.Kind == SplitParts.Kind.ByteSplit
                                ? "; this helper joins them when you download them with it." : "; TalkBuddy lists them as one model."));
                SetStatus($"Downloaded to {folder}");
                if (_helper is not null)
                {
                    // Said where the person is looking, so a finished window doesn't still ask for Download
                    _helperDone = true;
                    HelperNote.Text = _readerFor is not null
                        ? $"Done. The {_helper.Title} is beside the model in {folder}. You can close this window and show the model your picture again."
                        : $"Done. The {_helper.Title} is in {folder}. You can close this window; TalkBuddy picks it up by itself.";
                }
            }
            else
            {
                ShowLog($"This model comes in {plan.Count} parts. Downloading all of them into one folder.");
                if (plan.JoinedName is { } already && File.Exists(Path.Combine(folder, already)))
                {
                    ShowLog($"{already} is already here, so there's nothing to download.");
                    SetStatus("Already downloaded");
                    return;
                }
                var paths = new List<string>();
                for (int i = 0; i < plan.Count; i++)
                {
                    var have = Path.Combine(folder, plan.FileNames[i]);
                    if (File.Exists(have))
                    {
                        ShowLog($"Part {i + 1} of {plan.Count} is already here.");
                        paths.Add(have);
                        continue;
                    }
                    // Plain byte splits: only the first part starts with the model's own header.
                    bool checkHeader = plan.Kind == SplitParts.Kind.GgufSplit || i == 0;
                    paths.Add(await DownloadOneAsync(plan.Urls[i], folder, $"part {i + 1} of {plan.Count}", checkHeader, Track, ct));
                }
                if (plan.JoinedName is { } joinedName)
                {
                    var joined = Path.Combine(folder, joinedName);
                    if (!PathIsUnderFolder(joined, folder)) throw new InvalidOperationException("That link's file name isn't safe to save.");
                    SetStatus("Joining the parts into one model…");
                    ShowLog($"Joining the {plan.Count} parts into {joinedName}…");
                    Track(joined + ".joining");
                    var start = DateTime.UtcNow;
                    long total = paths.Sum(p => new FileInfo(p).Length);
                    await SplitParts.JoinAsync(paths, joined,
                        new Progress<double>(f => UpdateProgress((long)(f * total), total, start)), ct);
                    Track(null);
                    ShowLog($"Done. Saved as {joined}");
                }
                else ShowLog("Done. TalkBuddy lists the parts as one model; keep them together in this folder.");
                SetStatus($"All {plan.Count} parts downloaded to {folder}");
            }
            DownloadProgress.Value = 100;
        }
        catch (OperationCanceledException)
        {
            ShowLog("Cancelled.");
            SetStatus("Download cancelled");
            DownloadProgress.Value = 0;
            TryDeletePartial(destPath);
        }
        catch (TimeoutException ex)
        {
            ShowLog($"The download stalled: {ex.Message}");
            SetStatus("The download stopped getting data. Your connection may have dropped; press Download to try again.");
            TryDeletePartial(destPath);
        }
        catch (HttpRequestException ex)
        {
            ShowLog($"Network error: {ex.Message}");
            SetStatus("Download failed. Check the link and your connection.");
            TryDeletePartial(destPath);
        }
        catch (InvalidOperationException ex)
        {
            ShowLog($"Blocked: {ex.Message}");
            SetStatus("Download blocked. See What happened for details.");
            TryDeletePartial(destPath);
        }
        catch (Exception ex)
        {
            ShowLog($"Error: {ex.Message}");
            SetStatus("Download failed");
            TryDeletePartial(destPath);
        }
        finally
        {
            _isDownloading = false;
            _dlCts?.Dispose();
            _dlCts = null;
            SetDownloadingState(false);
            if (_helperDone) ActionBtn.Content = "Close";
        }
    }

    /// <summary>
    /// One file: every redirect validated, streamed to "{name}.part", first bytes checked against what the
    /// name claims (unless <paramref name="checkHeader"/> is false, for the middle of a byte-split model), size
    /// checked, then renamed. <paramref name="tracking"/> hears the .part path so a failure can delete it.
    /// Returns the saved path. Throws on any problem.
    /// </summary>
    private async Task<string> DownloadOneAsync(string url, string folder, string? partNote, bool checkHeader,
        Action<string?> tracking, CancellationToken ct)
    {
        ShowLog($"Connecting to {url}…");
        SetStatus(partNote is null ? "Connecting…" : $"Connecting ({partNote})…");
        string? destPath;
        // Every hop (including the first) is validated before it is requested
        var (sent, expectedSha256) = await SendValidatedAsync(new Uri(url), ct);
        using var response = sent;
        response.EnsureSuccessStatusCode();

        // A login/landing page saved as a "model" is a common silent failure
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The site returned a web page instead of a file (you may need to log in on the site first).");

        // A helper file with a name of its own (a word list is just "tokenizer.json" on the server; a picture reader is
        // named after its chat model, so TalkBuddy pairs them)
        bool asked = _helper is not null && url == _helper.Url;
        var filename = asked && _readerFor is { } model ? HelperFiles.ReaderNameFor(model)
                     : asked && _helper is { SaveAs.Length: > 0 } named ? named.SaveAs
                     : ExtractFilename(response, url);

        // Block known-dangerous extensions regardless of what the user selected
        var ext = Path.GetExtension(filename);
        if (_blockedExtensions.Contains(ext))
            throw new InvalidOperationException(
                $"The server is sending a '{ext}' file, which is not a model format. Download cancelled for your safety.");

        if (!_modelExtensions.Contains(ext) && !string.IsNullOrEmpty(ext) && _helper is null)
            ShowLog($"Note: '{ext}' is an unusual extension for a model file. Continuing anyway.");

        var finalPath = Path.Combine(folder, filename);

        // Abort if Content-Disposition tried to escape the destination folder
        if (!PathIsUnderFolder(finalPath, folder))
            throw new InvalidOperationException(
                "The server specified a path that would save the file outside your models folder. Download cancelled for your safety.");

        // Never overwrite an existing file (a failed download used to delete the user's model)
        if (File.Exists(finalPath))
            throw new InvalidOperationException(
                $"A file named \"{filename}\" already exists in your models folder. Rename or move it first, then download again.");

        Directory.CreateDirectory(folder);
        destPath = finalPath + ".part"; // only the .part file is ever deleted on failure
        tracking(destPath);

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        ShowLog($"File: {filename}");
        ShowLog(totalBytes > 0 ? $"Size: {FormatBytes(totalBytes)}" : "Size: unknown");

        // Disk space check (aborts when free space is below the known size)
        string? lowSpace = null;
        if (totalBytes > 0)
        {
            try
            {
                var root = Path.GetPathRoot(folder);
                if (!string.IsNullOrEmpty(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.AvailableFreeSpace < totalBytes)
                        lowSpace = $"Not enough disk space: {FormatBytes(drive.AvailableFreeSpace)} free, but the file is {FormatBytes(totalBytes)}.";
                }
            }
            catch { /* DriveInfo unavailable, non-fatal */ }
            if (lowSpace != null) throw new InvalidOperationException(lowSpace);
        }

        if (totalBytes > 25_000_000_000L)
            ShowLog($"Large file: {FormatBytes(totalBytes)}. This will take a while.");

        ShowLog($"Saving to: {finalPath}");
        SetStatus(partNote is null ? $"Downloading {filename}…" : $"Downloading {partNote}: {filename}…");

        long downloaded = 0;
        // Hashed as it arrives (no second read of a 20 GB file), when Hugging Face named a checksum to compare with
        using var hash = expectedSha256 is null ? null : System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        using (var contentStream = await response.Content.ReadAsStreamAsync(ct))
        using (var fileStream    = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
        {

        var  buffer     = new byte[81920];
        var  startTime  = DateTime.UtcNow;
        int  read;

        // First bytes of the download: validated against the claimed extension as soon
        // as enough have arrived, so a mislabeled executable aborts immediately instead
        // of after a 10 GB transfer
        var  headerBytes   = new byte[16];
        int  headerFilled  = 0;
        bool headerChecked = false;

        using var watch = new Services.StallWatch(ct);   // nothing for a minute: stalled, said so (not a frozen bar forever)
        while ((read = await watch.ReadAsync(contentStream, buffer, downloaded)) > 0)
        {
            if (!headerChecked)
            {
                var take = Math.Min(read, headerBytes.Length - headerFilled);
                Array.Copy(buffer, 0, headerBytes, headerFilled, take);
                headerFilled += take;
                if (headerFilled == headerBytes.Length)
                {
                    if (checkHeader) ValidateFirstBytes(ext, headerBytes, headerFilled);
                    headerChecked = true;
                }
            }
            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
            hash?.AppendData(buffer, 0, read);
            downloaded += read;
            UpdateProgress(downloaded, totalBytes, startTime);
        }

        // Files smaller than the header buffer still get checked once at EOF
        if (!headerChecked && checkHeader)
            ValidateFirstBytes(ext, headerBytes, headerFilled);

        await fileStream.FlushAsync(ct);
        } // streams closed here so the .part file can be renamed

        if (totalBytes > 0 && downloaded != totalBytes)
            throw new IOException(
                $"Download incomplete: received {FormatBytes(downloaded)} of {FormatBytes(totalBytes)}.");

        if (hash is not null)
        {
            if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), expectedSha256, StringComparison.Ordinal))
                throw new IOException("The file doesn't match the checksum Hugging Face published, so it wasn't kept. Please try again.");
            ShowLog("Matches Hugging Face's checksum.");
        }
        else ShowLog("This site published no checksum for the file; it was checked by its size and first bytes.");

        // Last safety net: a GGUF model that arrived without its .gguf name still gets one, so
        // TalkBuddy (which lists *.gguf) can see it.
        // (Not the first part of a byte-split model: it starts like one, but is only a part until the parts are joined)
        if (!finalPath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && StartsWithGguf(destPath)
            && SplitParts.FromFileName(Path.GetFileName(finalPath)) is not { Kind: SplitParts.Kind.ByteSplit })
        {
            finalPath += ".gguf";
            ShowLog($"Named it {Path.GetFileName(finalPath)} (it's a GGUF model).");
        }

        File.Move(destPath, finalPath); // throws if something appeared at the target meanwhile
        tracking(null);                 // nothing left to clean up

        ShowLog($"Done. Saved as {finalPath}");
        return finalPath;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void SetDownloadingState(bool downloading)
    {
        ActionBtn.Content   = downloading ? "Cancel" : "Download";
        ActionBtn.IsEnabled = true;
        UrlBox.IsEnabled    = !downloading;
        RbChat.IsEnabled    = !downloading;
        RbImage.IsEnabled   = !downloading;
        RbVae.IsEnabled     = !downloading;
        RbVideo.IsEnabled   = !downloading;
        RbEncoder.IsEnabled = !downloading;
        RbStyle.IsEnabled   = !downloading;
        RbUpscaler.IsEnabled = !downloading;
        PasteBtn.IsEnabled  = !downloading;

        DownloadProgress.IsVisible = downloading;
        ProgressLabel.IsVisible    = downloading;
        if (!downloading) DownloadProgress.Value = 0;
    }

    private void UpdateProgress(long downloaded, long total, DateTime startTime)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var elapsed  = (DateTime.UtcNow - startTime).TotalSeconds;
            var speedBps = elapsed > 0.5 ? downloaded / elapsed : 0;

            double pct = total > 0 ? (double)downloaded / total * 100 : 0;
            DownloadProgress.Value = pct;

            var dlStr    = FormatBytes(downloaded);
            var totalStr = total > 0 ? $" / {FormatBytes(total)}" : "";
            var speedStr = speedBps > 0 ? $"  ·  {speedBps / 1_000_000.0:F1} MB/s" : "";

            string etaStr = "";
            if (speedBps > 0 && total > 0)
            {
                var remaining = (total - downloaded) / speedBps;
                etaStr = remaining < 60
                    ? $"  ·  {remaining:F0}s left"
                    : $"  ·  {remaining / 60:F0}m {remaining % 60:F0}s left";
            }

            ProgressLabel.Text = $"{dlStr}{totalStr}{speedStr}{etaStr}";
        });
    }

    private static string? RawHeader(HttpResponseMessage response, string name) =>
        response.Content.Headers.TryGetValues(name, out var v) || response.Headers.TryGetValues(name, out v)
            ? string.Join(";", v) : null;

    private static string? QueryValue(string url, string key)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        foreach (var part in uri.Query.TrimStart('?').Split('&'))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && Uri.UnescapeDataString(part[..eq]).Equals(key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
        }
        return null;
    }

    /// <summary>filename*=UTF-8''name.gguf (preferred) or filename="name.gguf" from a Content-Disposition value.</summary>
    private static string? FileNameFromDisposition(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var star = System.Text.RegularExpressions.Regex.Match(value, @"filename\*\s*=\s*(?:[\w-]+'[^']*')?([^;]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (star.Success)
        {
            var decoded = Uri.UnescapeDataString(star.Groups[1].Value.Trim().Trim('"'));
            if (decoded.Length > 0) return decoded;
        }
        var plain = System.Text.RegularExpressions.Regex.Match(value, @"filename\s*=\s*""?([^"";]+)""?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return plain.Success && plain.Groups[1].Value.Trim().Length > 0 ? plain.Groups[1].Value.Trim() : null;
    }

    /// <summary>True when the file starts with the GGUF signature (a chat/image model whatever its name).</summary>
    private static bool StartsWithGguf(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return f.Read(magic) == 4 && magic[0] == (byte)'G' && magic[1] == (byte)'G' && magic[2] == (byte)'U' && magic[3] == (byte)'F';
        }
        catch { return false; }
    }

    private void ShowLog(string line)
    {
        Dispatcher.UIThread.Post(() =>
        {
            LogSectionLabel.IsVisible = true;
            LogBorder.IsVisible       = true;
            LogText.Text += line + "\n";
            LogScroll.Offset = new Vector(0, double.MaxValue);
        });
    }

    private void SetStatus(string text) =>
        Dispatcher.UIThread.Post(() => StatusLabel.Text = text);

    private static string ExtractFilename(HttpResponseMessage response, string url)
    {
        string raw;
        var cd = response.Content.Headers.ContentDisposition;
        if (!string.IsNullOrWhiteSpace(cd?.FileNameStar))      raw = cd.FileNameStar;
        else if (!string.IsNullOrWhiteSpace(cd?.FileName))      raw = cd.FileName.Trim('"');
        // Hugging Face's file servers end the header with a stray ";", which .NET's strict parser
        // rejects (ContentDisposition comes back null). Read the raw header ourselves, then the
        // filename that file links carry in their response-content-disposition parameter.
        else if (FileNameFromDisposition(RawHeader(response, "Content-Disposition")) is { } fromHeader) raw = fromHeader;
        else if (FileNameFromDisposition(QueryValue(url, "response-content-disposition")) is { } fromLink) raw = fromLink;
        else if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var seg = uri.Segments[^1].TrimEnd('/');
            raw = string.IsNullOrEmpty(seg) ? "downloaded_model.bin" : Uri.UnescapeDataString(seg);
        }
        else raw = "downloaded_model.bin";

        // Path.GetFileName strips any directory component, blocking ../../ traversal from Content-Disposition
        // Windows silently drops trailing dots/spaces ("run.bat." becomes run.bat), so trim them
        // BEFORE the extension checks run
        var name = Path.GetFileName(Sanitize(raw)).TrimEnd('.', ' ');
        if (string.IsNullOrEmpty(name))
            throw new InvalidOperationException("The server gave an unusable file name. Download cancelled.");
        return name;
    }

    // Unicode bidi-override characters (RTLO U+202E being the classic) are valid Windows
    // filename chars but can visually disguise a name: "cod.exe" renders as "exe.doc".
    // Display hygiene on top of the extension/content checks, which see the real bytes.
    private static readonly char[] _bidiControlChars =
    {
        '\u200E', '\u200F', '\u202A', '\u202B', '\u202C', '\u202D', '\u202E',
        '\u2066', '\u2067', '\u2068', '\u2069',
    };

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars   = new List<char>(name.Length);
        foreach (var c in name)
        {
            if (Array.IndexOf(_bidiControlChars, c) >= 0) continue; // strip, don't replace
            chars.Add(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        return new string(chars.ToArray());
    }

    private static void TryDeletePartial(string? destPath)
    {
        try { if (destPath != null && File.Exists(destPath)) File.Delete(destPath); } catch { }
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000.0:F1} GB" :
        bytes >= 1_000_000     ? $"{bytes / 1_000_000.0:F0} MB"     :
        bytes >= 1_000         ? $"{bytes / 1_000.0:F0} KB"          :
                                 $"{bytes} B";
}
