using System;
using System.Collections.Generic;
using System.Linq;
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
        public string    FitBadge     { get; }
        public string    FitTip       { get; }
        public bool      HasFitBadge  => !string.IsNullOrEmpty(FitBadge);
        public bool      HasAgentBadge { get; }

        public PickerItem(ModelInfo info, bool isCurrent, bool vramHints, bool toolsActive = false)
        {
            Info           = info;
            IsCurrent      = isCurrent;
            HasAgentBadge  = toolsActive;
            if (vramHints)
            {
                var (badge, tip) = GpuInfo.FitHint(info.SizeBytes);
                FitBadge = badge;
                FitTip   = tip;
            }
            else { FitBadge = ""; FitTip = ""; }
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
        string                   title          = "Select Model",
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
            VramNote.Text         = "⚠ Low VRAM mode only offloads CLIP+VAE encoders — the main model still loads onto your GPU.";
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

        var favItems = visible
            .Where(m => favSet.Contains(m.Id))
            .OrderBy(m => _favorites.IndexOf(m.Id))
            .Select(m => new PickerItem(m, m.Id == _currentId, _showVramHints, _toolsActive))
            .ToList();

        var allItems = visible
            .Where(m => !favSet.Contains(m.Id))
            .Select(m => new PickerItem(m, m.Id == _currentId, _showVramHints, _toolsActive))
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
        FavToggleBtn.Content   = sel == null            ? "☆ Favorite"
                               : SelectedIsFavorite     ? "⭐ Unfavorite"
                               :                          "☆ Favorite";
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
