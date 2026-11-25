using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class ModelPickerWindow : Window
{
    private readonly IReadOnlyList<ModelInfo> _allModels;
    private readonly List<string>             _favorites;
    private readonly string?                  _currentId;
    private readonly Action                   _onFavoritesChanged;
    private readonly bool                     _showVramHints;
    private readonly bool                     _toolsActive;
    private readonly HardwareProfile?         _hardware;
    private readonly bool                     _cpuOnly;

    private sealed class PickerItem
    {
        public ModelInfo Info         { get; }
        public bool      IsCurrent    { get; }
        public string    Display      => Info.DisplayName;
        public string    SizeLabel    => Info.SizeLabel;
        public bool      HasSize      => !string.IsNullOrEmpty(Info.SizeLabel);
        /// <summary>"Fits", "Tight" or "Too big" (plain words and a colour, not an emoji).</summary>
        public string    FitBadge     { get; }
        public string    FitTip       { get; }
        public IBrush    FitDot       { get; }
        public IBrush    FitBack      { get; }
        public bool      HasFitBadge  => !string.IsNullOrEmpty(FitBadge);
        public bool      HasAgentBadge { get; }
        /// <summary>Size class from the file name, e.g. "27B".</summary>
        public string    Params       { get; }
        public bool      HasParams    => Params.Length > 0;
        /// <summary>How the weights are packed, e.g. "Q4_K_M" or "IQ3_XXS".</summary>
        public string    Quant        { get; }
        public bool      HasQuant     => Quant.Length > 0;
        /// <summary>A mixture-of-experts chat model (read from the file): quick even when it spills into RAM.</summary>
        public bool      IsExperts    { get; }
        public string    ExpertsTip   { get; } = "";
        /// <summary>
        /// No supported graphics card, and packed as Q4_0 or IQ4_NL: llama.cpp rearranges these for the processor's
        /// fast instructions (AVX2/AVX-512, ARM), so they read prompts and answer noticeably quicker there.
        /// </summary>
        public bool      IsCpuQuick   { get; }
        public const string CpuQuickTip = "Packed as Q4_0 or IQ4_NL, which the engine runs especially fast on a processor. " +
                                          "A good choice for a computer without a graphics card.";
        public string    CpuQuickTipText => CpuQuickTip;

        private static readonly Regex ParamsRx = new(@"(?<![A-Za-z0-9.])(\d+(?:\.\d+)?)[Bb](?![A-Za-z0-9])", RegexOptions.Compiled);
        private static readonly Regex QuantRx = new(@"(?<![A-Za-z0-9])((?:UD-)?I?Q\d(?:_[A-Z0-9]+)*|P?Q\d_\d|BF16|F16|F32|FP16|FP8)(?![A-Za-z0-9])",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public PickerItem(ModelInfo info, bool isCurrent, bool fitHints, bool toolsActive = false, long chatSystemRam = -1)
        {
            Info           = info;
            IsCurrent      = isCurrent;
            HasAgentBadge  = toolsActive;
            var name = Path.GetFileNameWithoutExtension(info.Id);
            if (string.IsNullOrEmpty(name)) name = info.DisplayName;
            Params = ParamsRx.Match(name) is { Success: true } p ? p.Groups[1].Value + "B" : "";
            Quant  = QuantRx.Match(name) is { Success: true } q ? q.Groups[1].Value.ToUpperInvariant() : "";
            FitBadge = ""; FitTip = ""; FitDot = Brushes.Transparent; FitBack = Brushes.Transparent;
            IsCpuQuick = chatSystemRam >= 0 && GpuInfo.CudaGpus.Count == 0
                         && Quant is "Q4_0" or "IQ4_NL";
            if (chatSystemRam >= 0 && info.Id.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
                && GgufReader.Read(info.Id) is { IsMixtureOfExperts: true } meta)
            {
                IsExperts  = true;
                ExpertsTip = $"A mixture-of-experts model: only {(meta.ExpertsUsed > 0 ? meta.ExpertsUsed.ToString() : "a few")} of its {meta.ExpertCount} experts work on each word, "
                           + "so it stays quick even when it doesn't fit your graphics card, and even on the processor alone.";
            }
            if (chatSystemRam >= 0 && info.SizeBytes > 0)
            {
                // Chat models: anything that fits in graphics memory plus most of system memory runs;
                // the part that doesn't fit on the card runs on the processor (slower, but it works).
                long vram = GpuInfo.CudaGpus.Sum(g => g.VramBytes);
                double need = info.SizeBytes * 1.1 + (512L << 20);
                double gb(double b) => b / (1L << 30);
                string dot;
                if (vram > 0 && need <= vram)
                {
                    FitBadge = "Fits"; dot = "#7FC88C";
                    FitTip = $"Fits on your graphics card: needs about {gb(need):F1} GB of its {gb(vram):F1} GB. Fastest.";
                }
                // Shared: the engine maps the file and keeps what doesn't fit the card in RAM, so the model
                // only has to fit card + most of RAM (gpt-oss-120b, 63 GB, ran at 18 words/s on 12 GB + 62 GB).
                else if (info.SizeBytes * 1.02 + (1L << 30) <= vram + chatSystemRam * 0.9)
                {
                    FitBadge = vram > 0 ? "Shared" : "Processor"; dot = "#E8B54A";
                    FitTip = vram > 0
                        ? $"Bigger than your graphics card's {gb(vram):F1} GB, so part runs on the processor."
                          + (IsExperts ? " As a mixture-of-experts model it stays quick." : " It works, but replies are slower.")
                        : "Runs on the processor (no supported graphics card found)."
                          + (IsExperts ? " As a mixture-of-experts model it stays quick." : " It works, but replies are slower.");
                }
                else
                {
                    FitBadge = "Too big"; dot = "#E5735F";
                    FitTip = $"Needs about {gb(need):F1} GB, more than your graphics card and system memory together. It probably won't load.";
                }
                var cc = Color.Parse(dot);
                FitDot = new SolidColorBrush(cc);
                FitBack = new SolidColorBrush(Color.FromArgb(0x24, cc.R, cc.G, cc.B));
            }
            else if (fitHints)
            {
                var (badge, tip) = GpuInfo.FitHint(info.SizeBytes);
                FitTip = tip;
                (FitBadge, var dot) = badge switch
                {
                    "✅" => ("Fits", "#7FC88C"),
                    "⚠️" => ("Tight", "#E8B54A"),
                    "❌" => ("Too big", "#E5735F"),
                    _ => ("", "#00000000"),
                };
                var c = Color.Parse(dot);
                FitDot = new SolidColorBrush(c);
                FitBack = new SolidColorBrush(Color.FromArgb(0x24, c.R, c.G, c.B));
            }
        }
    }

    public ModelPickerWindow()
    {
        InitializeComponent();
        _allModels          = [];
        _favorites          = [];
        _onFavoritesChanged = () => { };
    }

    public ModelPickerWindow(
        IReadOnlyList<ModelInfo> models,
        List<string>             favorites,
        string?                  currentId,
        Action                   onFavoritesChanged,
        string                   title          = "Choose a model",
        bool                     showVramHints  = false,
        bool                     toolsActive    = false,
        HardwareProfile?         hardware       = null,
        bool                     cpuOnly        = false)
    {
        InitializeComponent();
        Title               = title;
        _allModels          = models;
        _favorites          = favorites;
        _currentId          = currentId;
        _onFavoritesChanged = onFavoritesChanged;
        _showVramHints      = showVramHints;
        _toolsActive        = toolsActive;
        _hardware           = hardware;
        _cpuOnly            = cpuOnly;

        if (showVramHints)
        {
            VramInfoRow.IsVisible = true;
            VramLabel.Text        = GpuInfo.VramLabel;
            VramNote.Text         = "Big picture models can still run: Low VRAM mode keeps part of them in system memory, which is slower.";
        }
        else if (hardware is not null)
        {
            VramInfoRow.IsVisible = true;
            VramLabel.Text = "Select a model for a rough memory guide";
            VramNote.Text = "Model size, context settings, and other running apps all affect how comfortably a model runs.";
        }

        RebuildLists("");
        if (currentId != null) PreSelectCurrent();
    }

    private void PreSelectCurrent()
    {
        var favItem = FavsList.Items.Cast<PickerItem>().FirstOrDefault(p => p.Info.Id == _currentId);
        if (favItem != null) { FavsList.SelectedItem = favItem; return; }
        var allItem = AllList.Items.Cast<PickerItem>().FirstOrDefault(p => p.Info.Id == _currentId);
        if (allItem != null) AllList.SelectedItem = allItem;
    }

    private void RebuildLists(string filter)
    {
        var search = filter.Trim();
        var favSet = new HashSet<string>(_favorites, StringComparer.OrdinalIgnoreCase);

        var visible = _allModels
            .Where(m => string.IsNullOrEmpty(search) ||
                        m.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Fit chips: picture models use the graphics card only; chat models that run on this computer
        // can share the work with the processor (see PickerItem).
        long ChatRam(ModelInfo m) => !_showVramHints && _hardware is not null
            && m.Backend is BackendType.LLamaSharp or BackendType.BuiltIn ? Math.Max(0, _hardware.SystemMemoryBytes) : -1;

        var favItems = visible
            .Where(m => favSet.Contains(m.Id))
            .OrderBy(m => _favorites.IndexOf(m.Id))
            .Select(m => new PickerItem(m, m.Id == _currentId, _showVramHints, _toolsActive, ChatRam(m)))
            .ToList();

        var allItems = visible
            .Where(m => !favSet.Contains(m.Id))
            .Select(m => new PickerItem(m, m.Id == _currentId, _showVramHints, _toolsActive, ChatRam(m)))
            .ToList();

        FavsList.Items.Clear();
        foreach (var item in favItems) FavsList.Items.Add(item);

        AllList.Items.Clear();
        foreach (var item in allItems) AllList.Items.Add(item);

        bool hasFavs = favItems.Count > 0;
        bool hasAll  = allItems.Count > 0;
        bool isEmpty = !hasFavs && !hasAll;

        FavsHeader.IsVisible = hasFavs;
        FavsBorder.IsVisible = hasFavs;
        AllHeader.IsVisible  = hasAll;
        AllBorder.IsVisible  = hasAll;
        EmptyLabel.IsVisible = isEmpty;

        UpdateBottomBar();
    }

    private PickerItem? SelectedItem =>
        (FavsList.SelectedItem as PickerItem) ??
        (AllList.SelectedItem as PickerItem);

    private bool SelectedIsFavorite => FavsList.SelectedItem is PickerItem;

    private void UpdateBottomBar()
    {
        var sel = SelectedItem;
        SelectBtn.IsEnabled    = sel != null;
        FavToggleBtn.IsEnabled = sel != null;
        FavText.Text           = SelectedIsFavorite ? "Unfavorite" : "Favorite";
        FavIcon.Opacity        = SelectedIsFavorite ? 1.0 : 0.7;
        if (_hardware is not null && !_showVramHints && sel is not null)
        {
            var advice = HardwareGuidance.ForChatModel(sel.Info, _hardware, _cpuOnly);
            VramLabel.Text = advice.Summary;
            VramNote.Text = advice.Detail;
        }
    }

    private void FavsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (FavsList.SelectedItem != null) AllList.SelectedItem = null;
        UpdateBottomBar();
    }

    private void AllList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (AllList.SelectedItem != null) FavsList.SelectedItem = null;
        UpdateBottomBar();
    }

    private void List_DoubleTapped(object? sender, TappedEventArgs e) => Confirm();

    private void FavToggleBtn_Click(object? sender, RoutedEventArgs e)
    {
        var sel = SelectedItem;
        if (sel == null) return;

        if (SelectedIsFavorite)
            _favorites.Remove(sel.Info.Id);
        else
            _favorites.Insert(0, sel.Info.Id);

        _onFavoritesChanged();
        RebuildLists(SearchBox.Text ?? "");
        ReSelectAfterRebuild(sel.Info.Id);
    }

    private void ReSelectAfterRebuild(string modelId)
    {
        var favItem = FavsList.Items.Cast<PickerItem>().FirstOrDefault(p => p.Info.Id == modelId);
        if (favItem != null) { FavsList.SelectedItem = favItem; return; }
        var allItem = AllList.Items.Cast<PickerItem>().FirstOrDefault(p => p.Info.Id == modelId);
        if (allItem != null) AllList.SelectedItem = allItem;
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var sel = SelectedItem?.Info.Id;
        RebuildLists(SearchBox.Text ?? "");
        if (sel != null) ReSelectAfterRebuild(sel);
    }

    private void CancelBtn_Click(object? sender, RoutedEventArgs e) => Close(null);
    private void SelectBtn_Click(object? sender, RoutedEventArgs e) => Confirm();

    private void Confirm()
    {
        var sel = SelectedItem;
        if (sel == null) return;
        Close(sel.Info);
    }
}
