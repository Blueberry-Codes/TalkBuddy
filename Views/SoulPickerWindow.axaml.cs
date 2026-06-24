using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TalkBuddy.Models;

namespace TalkBuddy.Views;

public partial class SoulPickerWindow : Window
{
    private readonly IReadOnlyList<SoulPreset> _allSouls;
    private readonly List<string>              _favorites;
    private readonly string?                   _currentName;
    private readonly Action                    _onFavoritesChanged;

    private sealed class PickerItem
    {
        public SoulPreset Info      { get; }
        public bool       IsCurrent { get; }
        public string     Display   => Info.Name;
        public string     Desc      => Info.Description;
        public bool       HasDesc   => !string.IsNullOrEmpty(Info.Description);

        public PickerItem(SoulPreset info, bool isCurrent)
        {
            Info      = info;
            IsCurrent = isCurrent;
        }
    }

    public SoulPickerWindow()
    {
        InitializeComponent();
        _allSouls           = [];
        _favorites          = [];
        _onFavoritesChanged = () => { };
    }

    public SoulPickerWindow(
        IReadOnlyList<SoulPreset> souls,
        List<string>              favorites,
        string?                   currentName,
        Action                    onFavoritesChanged)
    {
        InitializeComponent();
        _allSouls           = souls;
        _favorites          = favorites;
        _currentName        = currentName;
        _onFavoritesChanged = onFavoritesChanged;

        RebuildLists("");
        if (currentName != null) PreSelectCurrent();
    }

    private void PreSelectCurrent()
    {
        var favItem = FavsList.Items.Cast<PickerItem>().FirstOrDefault(p => p.Info.Name == _currentName);
        if (favItem != null) { FavsList.SelectedItem = favItem; return; }
        var allItem = AllList.Items.Cast<PickerItem>().FirstOrDefault(p => p.Info.Name == _currentName);
        if (allItem != null) AllList.SelectedItem = allItem;
    }

    private void RebuildLists(string filter)
    {
        var search = filter.Trim();
        var favSet = new HashSet<string>(_favorites, StringComparer.OrdinalIgnoreCase);

        var visible = _allSouls
            .Where(s => string.IsNullOrEmpty(search) ||
                        s.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        s.Description.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var favItems = visible
            .Where(s => favSet.Contains(s.Name))
            .OrderBy(s => _favorites.IndexOf(s.Name))
            .Select(s => new PickerItem(s, s.Name == _currentName))
            .ToList();

        var allItems = visible
            .Where(s => !favSet.Contains(s.Name))
            .Select(s => new PickerItem(s, s.Name == _currentName))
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
        FavToggleBtn.Content   = sel == null           ? "☆ Favorite"
                               : SelectedIsFavorite    ? "⭐ Unfavorite"
                               :                         "☆ Favorite";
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
            _favorites.Remove(sel.Info.Name);
        else
            _favorites.Insert(0, sel.Info.Name);

        _onFavoritesChanged();
        RebuildLists(SearchBox.Text ?? "");
        ReSelectAfterRebuild(sel.Info.Name);
    }

    private void ReSelectAfterRebuild(string soulName)
    {
        var favItem = FavsList.Items.Cast<PickerItem>().FirstOrDefault(p => p.Info.Name == soulName);
        if (favItem != null) { FavsList.SelectedItem = favItem; return; }
        var allItem = AllList.Items.Cast<PickerItem>().FirstOrDefault(p => p.Info.Name == soulName);
        if (allItem != null) AllList.SelectedItem = allItem;
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var sel = SelectedItem?.Info.Name;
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
