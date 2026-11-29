using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TalkBuddy.Controls;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

/// <summary>
/// The Souls window (Hearth): the old Soul Manager and Soul Forge in one place. The library of souls
/// sits on the left as glowing cards; the open soul is on the right with its glow colour, its forged
/// personality (roll, keep, or pick each trait), the exact words the model is told, and a real
/// "say hello" from the loaded model. Modal; returns the soul to talk with, or null.
/// </summary>
public partial class SoulsWindow : Window
{
    /// <summary>
    /// Runs one short reply with the given system prompt on the model loaded in the main window and
    /// returns its final text. Throws <see cref="InvalidOperationException"/> with a friendly message
    /// when the model can't be used right now. <c>onToken</c> may be called from any thread.
    /// </summary>
    public delegate Task<string> SayHelloHandler(string systemPrompt, Action<string> onToken, CancellationToken ct);

    public const string HelloQuestion = "Hi! Who are you?";

    private readonly string       _soulsDir;
    private readonly List<string> _favorites;
    private readonly List<string> _lockedSouls;
    private readonly Action       _onSave;
    private readonly Action<string, string?>? _onRenamed;   // (oldName, newName); newName null = deleted
    private readonly string?      _activeName;
    private readonly bool         _startNew;
    private readonly bool         _animate;
    private readonly SayHelloHandler? _sayHello;

    // ── Cards ────────────────────────────────────────────────────────────────

    private sealed record CardBrushes(IBrush Bg, IBrush Edge, IBrush NewBg);

    private sealed class SoulCard : INotifyPropertyChanged
    {
        private readonly CardBrushes _brushes;
        private readonly OrbColors _colors;
        private bool _on;

        public SoulCard(SoulPreset? soul, bool builtIn, bool favorite, bool userLocked, bool active, CardBrushes brushes)
        {
            Soul = soul; IsBuiltIn = builtIn; IsFavorite = favorite; IsUserLocked = userLocked; IsActive = active;
            _brushes = brushes;
            _colors = soul is null ? SoulColors.Amber : SoulColors.For(soul);
        }

        public SoulPreset? Soul       { get; }
        public bool   IsNewCard       => Soul is null;
        public bool   IsSoul          => Soul is not null;
        public bool   IsBuiltIn       { get; }
        public bool   IsUserLocked    { get; set; }
        public bool   IsLocked        => IsSoul && (IsBuiltIn || IsUserLocked);
        public bool   IsFavorite      { get; set; }
        public bool   IsActive        { get; }
        public string Name            => Soul is null ? "" : DisplayName(Soul.Name);
        public string Sub             => Soul?.Description ?? "";
        public Color  Core            => _colors.Core;
        public Color  Edge            => _colors.Edge;
        public Color  Deep            => _colors.Deep;
        public string Tip             => Soul is null ? "Roll a brand new personality"
                                       : IsBuiltIn ? $"{Name} comes with TalkBuddy"
                                       : IsUserLocked ? $"{Name} is locked against deleting" : Name;

        public bool On
        {
            get => _on;
            set { if (_on == value) return; _on = value; Raise(nameof(CardBg)); Raise(nameof(CardBorder)); }
        }

        public IBrush CardBg => IsNewCard
            ? (_on ? _brushes.NewBg : Brushes.Transparent)
            : (_on ? new SolidColorBrush(Color.FromArgb(0x1C, Edge.R, Edge.G, Edge.B)) : _brushes.Bg);
        public IBrush CardBorder => IsNewCard ? Brushes.Transparent : (_on ? new SolidColorBrush(Edge) : _brushes.Edge);

        public void Refresh()
        {
            Raise(nameof(IsFavorite)); Raise(nameof(IsLocked)); Raise(nameof(Tip));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private readonly List<SoulCard> _all = [];
    private readonly ObservableCollection<SoulCard> _visible = [];
    private CardBrushes _brushes = new(Brushes.Transparent, Brushes.Transparent, Brushes.Transparent);
    private SoulCard _newCard = null!;
    private SoulCard? _selected;   // the open saved soul (null while forging a new one)
    private bool _isNew;

    // True while the form or list is changed from code, so change handlers don't react.
    private bool _suppress;
    private string _clean = "";
    private string _loadedVersion = "1.0";

    // ── Forge state ──────────────────────────────────────────────────────────

    private readonly Random _rng = new();
    private bool _forged;                 // this soul has a personality recipe (trait tiles shown)
    private bool _promptFollows;          // the words are rewritten whenever a trait changes
    private bool _descFollows;            // the one-liner follows the traits too, until typed over
    private int _length = 1;              // 0 short, 1 balanced, 2 long
    private string? _origin;              // backstory sentence with the subject filled in
    private string? _originTemplate;      // the same with {domain}, when known
    private readonly bool[] _keep = new bool[7];   // 0 archetype 1 tone 2 subject 3 quirk 4 quirk 5 speech 6 backstory
    private string _glow = "Amber";
    private string _voice = "";   // the soul's speaking voice (Kokoro id); empty = Settings' voice
    private DispatcherTimer? _rollTimer;
    private Dictionary<string, SoulRecipe>? _historyRecipes;

    // ── Hello / closing / questions ──────────────────────────────────────────

    private CancellationTokenSource? _helloCts;
    private SoulPreset? _result;

    /// <summary>The soul to talk with, once the window closes ("Talk with ..."); null otherwise.</summary>
    public SoulPreset? ChosenSoul => _result;
    private bool _closeConfirmed;
    private TaskCompletionSource<string>? _ask;

    private readonly Dictionary<string, Button> _glowButtons = new(StringComparer.OrdinalIgnoreCase);

    public SoulsWindow()
    {
        InitializeComponent();
        _soulsDir = ""; _favorites = []; _lockedSouls = []; _onSave = () => { };
        _animate = true;
    }

    /// <param name="activeName">The soul the chat is using now (marked "talking now", opened first).</param>
    /// <param name="startNew">Open on a freshly forged soul instead of the active one.</param>
    /// <param name="animate">The Gentle animations setting: breathing orb and rolling dice.</param>
    public SoulsWindow(string soulsDir, List<string> favorites, List<string> lockedSouls, Action onSave,
                       Action<string, string?>? onRenamed = null, string? activeName = null, bool startNew = false,
                       bool animate = true, SayHelloHandler? sayHello = null, string? defaultVoice = null)
    {
        InitializeComponent();
        _defaultVoice = string.IsNullOrEmpty(defaultVoice) ? VoiceFiles.DefaultVoice : defaultVoice;
        SoulVoiceCombo.ItemsSource = new[] { $"Settings' voice ({VoiceFiles.FindVoice(_defaultVoice).Name})" }
            .Concat(VoiceFiles.EnglishVoices.Select(v => $"{v.Name}, {v.Description}")).ToList();
        SoulVoiceListenBtn.IsEnabled = VoiceOut.Available;
        _soulsDir    = soulsDir;
        _favorites   = favorites;
        _lockedSouls = lockedSouls;
        _onSave      = onSave;
        _onRenamed   = onRenamed;
        _activeName  = activeName;
        _startNew    = startNew;
        _animate     = animate;
        _sayHello    = sayHello;
    }

    /// <summary>"TalkBuddy Default" reads as just "TalkBuddy", the same as in the main window.</summary>
    private static string DisplayName(string name) =>
        name.EndsWith(" Default", StringComparison.OrdinalIgnoreCase) ? name[..^" Default".Length] : name;

    private IBrush Res(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : fallback;

    private void Window_Opened(object? sender, EventArgs e)
    {
        _brushes = new CardBrushes(Res("GlassBg", Brushes.Transparent), Res("GlassEdge", Brushes.Gray), Res("AccentSoftBg", Brushes.Transparent));
        _newCard = new SoulCard(null, false, false, false, false, _brushes);
        SoulList.ItemsSource = _visible;

        BigOrb.Animate = _animate;
        var back = SoulColors.For(_activeName);
        BackOrb.Core = back.Core; BackOrb.Edge = back.Edge; BackOrb.Deep = back.Deep;

        BuildGlowButtons();
        FillCombos();
        foreach (var dice in this.GetLogicalDescendants().OfType<HearthIcon>().Where(i => i.Classes.Contains("dice")))
            dice.RenderTransform = new RotateTransform();   // what the rolling wobble animates

        RefreshList(null, open: false);
        var active = _all.FirstOrDefault(c => c.Soul!.Name.Equals(_activeName ?? "", StringComparison.OrdinalIgnoreCase));
        if (_startNew || (_all.Count == 0)) StartNewSoul();
        else LoadCard(active ?? _all.OrderByDescending(c => c.IsFavorite).ThenBy(c => c.Soul!.Name).First());
        HighlightCurrent();
    }

    // ── Setup ────────────────────────────────────────────────────────────────

    private void BuildGlowButtons()
    {
        var ghost = this.TryFindResource("HearthGhost", ActualThemeVariant, out var t) ? t as Avalonia.Styling.ControlTheme : null;
        foreach (var (name, c) in SoulColors.Choices)
        {
            var dot = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                Background = new RadialGradientBrush
                {
                    Center = new RelativePoint(0.38, 0.32, RelativeUnit.Relative),
                    GradientOrigin = new RelativePoint(0.38, 0.32, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(c.Core, 0), new GradientStop(c.Edge, 0.7), new GradientStop(c.Deep, 1.1) },
                },
            };
            var b = new Button
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Padding = new Thickness(0),
                BorderThickness = new Thickness(2), Content = dot, Tag = name,
            };
            if (ghost is not null) b.Theme = ghost;
            ToolTip.SetTip(b, $"Glow: {name}");
            AutomationProperties.SetName(b, $"{name} glow");
            b.Click += GlowBtn_Click;
            _glowButtons[name] = b;
            GlowPanel.Children.Add(b);
        }
    }

    private void FillCombos()
    {
        var template = new FuncDataTemplate<string>((s, _) => new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap });
        foreach (var (combo, items) in TraitCombos())
        {
            combo.ItemTemplate = template;
            foreach (var i in items) combo.Items.Add(i);
        }

        foreach (var g in SoulForge.Genres) GenreACombo.Items.Add(g);
        GenreACombo.SelectedItem = SoulForge.Genres.Contains("Cozy") ? "Cozy" : SoulForge.Genres[0];
        GenreBCombo.Items.Add("(the same style)");
        foreach (var g in SoulForge.Genres) GenreBCombo.Items.Add(g);
        GenreBCombo.SelectedIndex = 0;
    }

    private IEnumerable<(ComboBox Combo, string[] Items)> TraitCombos() =>
    [
        (ArchetypeCombo, SoulForge.Archetypes), (ToneCombo, SoulForge.Tones), (DomainCombo, SoulForge.Domains),
        (Quirk1Combo, SoulForge.Quirks), (Quirk2Combo, SoulForge.Quirks), (SpeechCombo, SoulForge.SpeechPatterns),
    ];

    // ── List ─────────────────────────────────────────────────────────────────

    /// <summary>Re-reads the souls folder. With <paramref name="open"/>, opens <paramref name="selectName"/> (or the first soul).</summary>
    private void RefreshList(string? selectName, bool open = true)
    {
        _all.Clear();
        if (Directory.Exists(_soulsDir))
        {
            var souls = new SoulManager();
            souls.LoadFromDirectory(_soulsDir);
            var favSet  = new HashSet<string>(_favorites, StringComparer.OrdinalIgnoreCase);
            var lockSet = new HashSet<string>(_lockedSouls, StringComparer.OrdinalIgnoreCase);
            foreach (var soul in souls.Souls)
            {
                var stem = Path.GetFileNameWithoutExtension(soul.FilePath ?? "");
                _all.Add(new SoulCard(soul, SoulManager.IsBuiltInStem(stem), favSet.Contains(soul.Name), lockSet.Contains(soul.Name),
                                      soul.Name.Equals(_activeName ?? "", StringComparison.OrdinalIgnoreCase), _brushes));
            }
        }

        if (!open) { ApplyFilter(); return; }

        var target = selectName is null ? null
            : _all.FirstOrDefault(c => c.Soul!.Name.Equals(selectName, StringComparison.OrdinalIgnoreCase));
        if (target is not null && !Matches(target, ListSearch.Text ?? ""))
        {
            // Hidden by the search: clear it so the soul just saved is in view.
            _suppress = true;
            try { ListSearch.Text = ""; } finally { _suppress = false; }
        }
        ApplyFilter();
        target ??= _visible.FirstOrDefault(c => c.IsSoul);
        if (target is null) StartNewSoul(); else LoadCard(target);
        HighlightCurrent();
    }

    private static bool Matches(SoulCard c, string term) =>
        string.IsNullOrWhiteSpace(term)
        || c.Soul!.Name.Contains(term.Trim(), StringComparison.OrdinalIgnoreCase)
        || c.Soul.Description.Contains(term.Trim(), StringComparison.OrdinalIgnoreCase);

    private void ApplyFilter()
    {
        var term = ListSearch.Text ?? "";
        var was = _suppress;
        _suppress = true;
        try
        {
            _visible.Clear();
            _visible.Add(_newCard);
            foreach (var c in _all.Where(c => Matches(c, term)).OrderByDescending(c => c.IsFavorite).ThenBy(c => c.Soul!.Name, StringComparer.OrdinalIgnoreCase))
                _visible.Add(c);
        }
        finally { _suppress = was; }
    }

    /// <summary>Lights the open soul's card and selects it in the list without reloading the form.</summary>
    private void HighlightCurrent()
    {
        var current = _isNew ? _newCard : _selected;
        _newCard.On = _isNew;
        foreach (var c in _all) c.On = ReferenceEquals(c, current);
        var was = _suppress;
        _suppress = true;
        try { SoulList.SelectedItem = current is not null && _visible.Contains(current) ? current : null; }
        finally { _suppress = was; }
    }

    private void ListSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_suppress) return;
        ApplyFilter();
        HighlightCurrent();
    }

    private async void SoulList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (SoulList.SelectedItem is not SoulCard card) return;
        if (card.IsNewCard ? _isNew : (!_isNew && ReferenceEquals(card, _selected))) return;

        var targetName = card.Soul?.Name;
        if (IsDirty())
        {
            HighlightCurrent();   // keep the highlight on what the form still shows while asking
            if (!await ConfirmLeaveAsync()) return;
        }

        // Saving may have rebuilt the list, so look the card up again.
        var target = targetName is null ? _newCard
            : _all.FirstOrDefault(c => c.Soul!.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase));
        if (target is null) { HighlightCurrent(); return; }
        if (target.IsNewCard) StartNewSoul(); else LoadCard(target);
        HighlightCurrent();
    }

    // ── Loading a soul ───────────────────────────────────────────────────────

    private void LoadCard(SoulCard card)
    {
        StopRolling();
        CancelHello();
        _selected = card;
        _isNew = false;

        var soul = card.Soul!;
        SoulPreset parsed = soul;
        try { parsed = SoulManager.ParseText(File.ReadAllText(soul.FilePath), soul.FilePath) ?? soul; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus($"Couldn't read the soul file: {ex.Message}"); }

        _suppress = true;
        try
        {
            NameBox.Text   = parsed.Name;
            DescBox.Text   = parsed.Description;
            AuthorBox.Text = parsed.Author;
            PromptBox.Text = parsed.SystemPrompt;
            _loadedVersion = string.IsNullOrWhiteSpace(parsed.Version) ? "1.0" : parsed.Version;
            _glow = CanonicalGlow(parsed.Glow) ?? SoulColors.DefaultGlowName(parsed.Name);
            _voice = parsed.Voice;

            var recipe = SoulRecipe.FromFields(parsed.Forge) ?? HistoryRecipeFor(parsed);
            _forged = recipe is not null;
            if (recipe is not null)
            {
                ShowRecipe(recipe);
                _promptFollows = Same(parsed.SystemPrompt, SoulForge.BuildPrompt(recipe, parsed.Name));
                _descFollows   = parsed.Description == recipe.Summary;
            }
            else { _promptFollows = false; _descFollows = false; }
            Array.Clear(_keep);
        }
        finally { _suppress = false; }

        ResetSample();
        MarkClean();
        SetStatus("");
        RefreshState();
        EditorScroll.Offset = default;
    }

    private void StartNewSoul()
    {
        StopRolling();
        CancelHello();
        _selected = null;
        _isNew = true;
        _forged = true;
        _promptFollows = true;
        _descFollows = true;
        _loadedVersion = "1.0";
        _voice = "";
        Array.Clear(_keep);

        _suppress = true;
        try
        {
            _length = 1;
            NameBox.Text = RollName();
            AuthorBox.Text = "SoulForge";
            _glow = SoulColors.Choices[_rng.Next(SoulColors.Choices.Count)].Name;
            ShowRecipe(RollRecipe(respectKeeps: false));
        }
        finally { _suppress = false; }

        Regenerate();
        ResetSample();
        MarkClean();   // a fresh roll isn't unsaved work; changing it is
        SetStatus("");
        RefreshState();
        EditorScroll.Offset = default;
    }

    private static bool Same(string a, string b) =>
        a.Replace("\r\n", "\n").Trim() == b.Replace("\r\n", "\n").Trim();

    private static string? CanonicalGlow(string? glow)
    {
        foreach (var (name, _) in SoulColors.Choices)
            if (name.Equals(glow?.Trim(), StringComparison.OrdinalIgnoreCase)) return name;
        return null;
    }

    /// <summary>
    /// Souls forged before recipes were saved in the file: the old Forge kept its last 20 rolls in
    /// %AppData%\TalkBuddy\SoulForgeHistory, so match by name to bring their traits back.
    /// </summary>
    private SoulRecipe? HistoryRecipeFor(SoulPreset soul)
    {
        if (!soul.Author.Equals("SoulForge", StringComparison.OrdinalIgnoreCase)) return null;
        if (_historyRecipes is null)
        {
            _historyRecipes = new Dictionary<string, SoulRecipe>(StringComparer.OrdinalIgnoreCase);
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "SoulForgeHistory");
            try
            {
                if (Directory.Exists(dir))
                    foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(File.ReadAllText(file));
                            var r = doc.RootElement;
                            string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                            int len = r.TryGetProperty("ResponseLength", out var l) && l.TryGetInt32(out var li) ? li : 1;
                            var name = S("Name");
                            if (name.Length == 0 || S("Archetype").Length == 0) continue;
                            var origin = S("Relationship");
                            _historyRecipes[name] = new SoulRecipe(S("Archetype"), S("Tone"), S("Domain"), S("Quirk1"), S("Quirk2"),
                                S("Speech"), Math.Clamp(len, 0, 2), origin.Length == 0 ? null : origin);   // newest wins
                        }
                        catch { /* skip a broken history file */ }
                    }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return _historyRecipes.TryGetValue(soul.Name, out var recipe) ? recipe : null;
    }

    // ── Forge ────────────────────────────────────────────────────────────────

    private static string Val(ComboBox c) => c.SelectedItem as string ?? "";

    private SoulRecipe ReadRecipe() => new(Val(ArchetypeCombo), Val(ToneCombo), Val(DomainCombo),
                                           Val(Quirk1Combo), Val(Quirk2Combo), Val(SpeechCombo), _length, _origin);

    private void ShowRecipe(SoulRecipe r)
    {
        var was = _suppress;
        _suppress = true;
        try
        {
            Select(ArchetypeCombo, r.Archetype);
            Select(ToneCombo, r.Tone);
            Select(DomainCombo, r.Domain);
            Select(Quirk1Combo, r.Quirk1);
            Select(Quirk2Combo, r.Quirk2);
            Select(SpeechCombo, r.Speech);
            _length = r.Length;
            _origin = r.Origin;
            _originTemplate = SoulForge.FindOriginTemplate(r.Origin, r.Domain);
            OriginText.Text = _origin is null ? "None, they just are who they are." : $"You {_origin}.";
        }
        finally { _suppress = was; }
    }

    // A value from an older soul that isn't in today's lists still shows (and saves) as it was.
    private static void Select(ComboBox combo, string value)
    {
        if (string.IsNullOrEmpty(value)) { combo.SelectedIndex = -1; return; }
        if (!combo.Items.Contains(value)) combo.Items.Insert(0, value);
        combo.SelectedItem = value;
    }

    private T Pick<T>(IReadOnlyList<T> arr) => arr[_rng.Next(arr.Count)];

    private string PickOther(IReadOnlyList<string> arr, string? exclude)
    {
        if (arr.Count <= 1 || string.IsNullOrEmpty(exclude)) return Pick(arr);
        string result;
        do { result = Pick(arr); } while (result == exclude);
        return result;
    }

    private (string? Origin, string? Template) RollOrigin(string domain)
    {
        // One chance in (n + 1) of no backstory at all.
        var choice = _rng.Next(SoulForge.DomainRelationships.Length + 1);
        if (choice == 0) return (null, null);
        var t = SoulForge.DomainRelationships[choice - 1];
        return (t.Replace("{domain}", domain), t);
    }

    private SoulRecipe RollRecipe(bool respectKeeps)
    {
        var cur = ReadRecipe();
        bool K(int i) => respectKeeps && _keep[i];
        var archetype = K(0) && cur.Archetype.Length > 0 ? cur.Archetype : Pick(SoulForge.Archetypes);
        var tone      = K(1) && cur.Tone.Length > 0 ? cur.Tone : Pick(SoulForge.Tones);
        var domain    = K(2) && cur.Domain.Length > 0 ? cur.Domain : Pick(SoulForge.Domains);
        var quirk2Kept = K(4) && cur.Quirk2.Length > 0 ? cur.Quirk2 : null;
        var quirk1    = K(3) && cur.Quirk1.Length > 0 ? cur.Quirk1 : PickOther(SoulForge.Quirks, quirk2Kept);
        var quirk2    = quirk2Kept ?? PickOther(SoulForge.Quirks, quirk1);
        var speech    = K(5) && cur.Speech.Length > 0 ? cur.Speech : Pick(SoulForge.SpeechPatterns);

        string? origin;
        if (K(6))
            origin = _originTemplate is not null ? _originTemplate.Replace("{domain}", domain) : cur.Origin;
        else
            origin = RollOrigin(domain).Origin;
        // How much they say is a preference, not a random trait, so it is never rolled.
        return new SoulRecipe(archetype, tone, domain, quirk1, quirk2, speech, cur.Length, origin);
    }

    /// <summary>Rewrites the words (and one-liner) from the traits, unless the person has taken them over.</summary>
    private void Regenerate()
    {
        if (_forged)
        {
            var r = ReadRecipe();
            var was = _suppress;
            _suppress = true;
            try
            {
                if (_promptFollows) PromptBox.Text = SoulForge.BuildPrompt(r, NameBox.Text);
                if (_descFollows) DescBox.Text = r.Summary;
            }
            finally { _suppress = was; }
        }
        RefreshState();
    }

    private string RollName()
    {
        var genreA = GenreACombo.SelectedItem as string ?? SoulForge.Genres[0];
        if (!SoulForge.GenreNames.TryGetValue(genreA, out var a)) return "";
        var first = Pick(a.First);
        if (FirstLastCheck.IsChecked != true) return first;
        var b = GenreBCombo.SelectedIndex > 0 && GenreBCombo.SelectedItem is string gb && SoulForge.GenreNames.TryGetValue(gb, out var tb) ? tb : a;
        return $"{first} {Pick(b.Last)}";
    }

    private void RollNameBtn_Click(object? sender, RoutedEventArgs e)
    {
        NameBox.Text = RollName();   // TextChanged rewrites the words that use the name
        Wobble(RollNameBtn);
    }

    private void Wobble(Button b)
    {
        if (!_animate) return;
        b.Classes.Add("rolling");
        DispatcherTimer.RunOnce(() => b.Classes.Remove("rolling"), TimeSpan.FromMilliseconds(360));
    }

    private void RollAllBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (!_forged) return;
        StopRolling();
        if (!_animate) { ShowRecipe(RollRecipe(respectKeeps: true)); Regenerate(); return; }

        // A quick shuffle (nine little rolls) before it settles, like dice.
        int ticks = 0;
        RollAllBtn.Classes.Add("rolling");
        ForgePanel.Classes.Add("rolling");
        _rollTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Normal, (_, _) =>
        {
            ShowRecipe(RollRecipe(respectKeeps: true));
            Regenerate();
            if (++ticks >= 9) StopRolling();
        });
        _rollTimer.Start();
    }

    private void StopRolling()
    {
        _rollTimer?.Stop();
        _rollTimer = null;
        RollAllBtn.Classes.Remove("rolling");
        ForgePanel.Classes.Remove("rolling");
    }

    private void RerollBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !int.TryParse(tag, out var i)) return;
        var r = ReadRecipe();
        r = i switch
        {
            0 => r with { Archetype = PickOther(SoulForge.Archetypes, r.Archetype) },
            1 => r with { Tone = PickOther(SoulForge.Tones, r.Tone) },
            2 => RerollDomain(r),
            3 => r with { Quirk1 = PickOther(SoulForge.Quirks, r.Quirk2) },
            4 => r with { Quirk2 = PickOther(SoulForge.Quirks, r.Quirk1) },
            5 => r with { Speech = PickOther(SoulForge.SpeechPatterns, r.Speech) },
            _ => r with { Origin = RollOrigin(r.Domain).Origin },
        };
        ShowRecipe(r);
        Regenerate();
        Wobble((Button)sender);
    }

    private SoulRecipe RerollDomain(SoulRecipe r)
    {
        var domain = PickOther(SoulForge.Domains, r.Domain);
        // The backstory mentions the subject, so it follows along.
        return r with { Domain = domain, Origin = _originTemplate?.Replace("{domain}", domain) ?? r.Origin };
    }

    private void TraitCombo_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (sender == DomainCombo && _originTemplate is not null)
        {
            _origin = _originTemplate.Replace("{domain}", Val(DomainCombo));
            OriginText.Text = $"You {_origin}.";
        }
        Regenerate();
    }

    private void KeepBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } b || !int.TryParse(tag, out var i)) return;
        _keep[i] = !_keep[i];
        b.Classes.Set("on", _keep[i]);
        ToolTip.SetTip(b, _keep[i] ? "Kept: rolling everything leaves this alone" : "Keep this when rolling everything");
    }

    private void LengthBtn_Click(object? sender, RoutedEventArgs e)
    {
        _length = sender == LengthShortBtn ? 0 : sender == LengthLongBtn ? 2 : 1;
        Regenerate();
    }

    private void ForgeItBtn_Click(object? sender, RoutedEventArgs e)
    {
        _forged = true;
        _promptFollows = true;
        _descFollows = string.IsNullOrWhiteSpace(DescBox.Text);
        _length = 1;
        Array.Clear(_keep);
        ShowRecipe(RollRecipe(respectKeeps: false));
        Regenerate();
        SetStatus("Rolled a personality. Nothing is saved until you press Save.");
    }

    private void RewriteBtn_Click(object? sender, RoutedEventArgs e)
    {
        _promptFollows = true;
        Regenerate();
    }

    // ── Voice ────────────────────────────────────────────────────────────────

    private readonly string _defaultVoice = VoiceFiles.DefaultVoice;
    private bool _showingVoice;
    private VoiceOut? _hello;

    /// <summary>Points the voice list at this soul's voice (0 = Settings' voice).</summary>
    private void ShowVoice()
    {
        int index = _voice.Length == 0 ? 0 : VoiceFiles.EnglishVoices.ToList().FindIndex(v => v.Id == _voice) + 1;
        if (SoulVoiceCombo.SelectedIndex == index) return;
        _showingVoice = true;
        SoulVoiceCombo.SelectedIndex = Math.Max(0, index);
        _showingVoice = false;
    }

    private void SoulVoiceCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_showingVoice || SoulVoiceCombo.SelectedIndex < 0) return;
        _voice = SoulVoiceCombo.SelectedIndex == 0 ? "" : VoiceFiles.EnglishVoices[SoulVoiceCombo.SelectedIndex - 1].Id;
        RefreshState();
    }

    private void SoulVoiceListenBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_hello?.IsSpeaking == true) { _hello.Stop(); return; }
        if (_hello is null)
        {
            _hello = new VoiceOut();
            _hello.SpeakingChanged += speaking => Avalonia.Threading.Dispatcher.UIThread.Post(() => SoulVoiceListenText.Text = speaking ? "Stop" : "Listen");
            _hello.Problem += message => Avalonia.Threading.Dispatcher.UIThread.Post(() => SetStatus(message));
            Closed += (_, _) => _hello?.Dispose();
        }
        var name = string.IsNullOrWhiteSpace(NameBox.Text) ? "a new soul" : DisplayName(NameBox.Text.Trim());
        var line = string.IsNullOrWhiteSpace(DescBox.Text) ? "" : " " + DescBox.Text.Trim().TrimEnd('.') + ".";
        _hello.Say($"Hi, I'm {name}.{line}", _voice.Length > 0 ? _voice : _defaultVoice);
    }

    private void GlowBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name }) return;
        _glow = name;
        RefreshState();
    }

    // ── Form changes ─────────────────────────────────────────────────────────
    // These use TextChanging, not TextChanged: Avalonia 11 posts TextChanged for later, by which
    // time _suppress is already off and a change made from code would look like typing.

    private void NameBox_TextChanging(object? sender, TextChangingEventArgs e)
    {
        if (_suppress) return;
        Regenerate();   // the words begin "Your name is ..."
    }

    private void DescBox_TextChanging(object? sender, TextChangingEventArgs e)
    {
        if (_suppress) return;
        _descFollows = false;
        RefreshState();
    }

    private void PromptBox_TextChanging(object? sender, TextChangingEventArgs e)
    {
        if (_suppress) return;
        _promptFollows = false;   // typed over: the traits stop rewriting the words
        RefreshState();
    }

    private void AnyField_TextChanging(object? sender, TextChangingEventArgs e)
    {
        if (_suppress) return;
        RefreshState();
    }

    // ── Dirty tracking ───────────────────────────────────────────────────────

    private string FormKey()
    {
        var parts = new List<string> { NameBox.Text ?? "", DescBox.Text ?? "", AuthorBox.Text ?? "", PromptBox.Text ?? "", _glow, _voice };
        if (_forged) parts.AddRange(ReadRecipe().ToFields().OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));
        return string.Join("\u001f", parts);
    }

    private void MarkClean() => _clean = FormKey();
    private bool IsDirty() => FormKey() != _clean;

    // ── State shown in the form ──────────────────────────────────────────────

    private void RefreshState()
    {
        ShowVoice();
        var dirty = IsDirty();
        var name  = NameBox.Text?.Trim() ?? "";
        var shown = name.Length == 0 ? "them" : DisplayName(name);
        var sel   = _isNew ? null : _selected;

        // Glow: the big orb, the soft light behind everything, and the ring on the chosen colour.
        var colors = SoulColors.ByGlowName(_glow) ?? SoulColors.Amber;
        BigOrb.Core = colors.Core; BigOrb.Edge = colors.Edge; BigOrb.Deep = colors.Deep;
        Ambient.Background = new RadialGradientBrush
        {
            Center = new RelativePoint(0.72, 0.06, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.72, 0.06, RelativeUnit.Relative),
            RadiusX = RelativeScalar.Parse("75%"),
            RadiusY = RelativeScalar.Parse("75%"),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x2E, colors.Edge.R, colors.Edge.G, colors.Edge.B), 0),
                new GradientStop(Colors.Transparent, 1),
            },
        };
        var ring = Res("TextPrimary", Brushes.White);
        foreach (var (key, b) in _glowButtons)
        {
            bool on = key.Equals(_glow, StringComparison.OrdinalIgnoreCase);
            b.BorderBrush = on ? ring : Brushes.Transparent;
        }

        // Forge vs hand-written.
        ForgePanel.IsVisible       = _forged;
        HandWrittenPanel.IsVisible = !_forged;
        RollAllBtn.IsVisible       = _forged;
        HandEditedNote.IsVisible   = _forged && !_promptFollows;
        LengthShortBtn.Classes.Set("on", _length == 0);
        LengthBalancedBtn.Classes.Set("on", _length == 1);
        LengthLongBtn.Classes.Set("on", _length == 2);
        for (int i = 0; i < _keep.Length; i++)
            if (this.FindControl<Button>($"KeepBtn{i}") is { } kb) kb.Classes.Set("on", _keep[i]);

        // Built-in / locked note.
        BuiltInNote.IsVisible = sel is { IsLocked: true };
        BuiltInText.Text = sel is { IsBuiltIn: true }
            ? $"{DisplayName(sel.Soul!.Name)} comes with TalkBuddy. Your changes will be saved as your own copy, so the original stays safe."
            : "Locked, so it can't be deleted by accident. The lock button below unlocks it.";

        // Actions.
        TalkBtn.IsEnabled = name.Length > 0;
        TalkText.Text = _isNew || dirty ? $"Save and talk with {shown}" : $"Talk with {shown}";
        SaveBtn.IsEnabled = _isNew || dirty;
        SaveText.Text = sel is { IsBuiltIn: true } ? "Save as my copy" : _isNew ? "Save soul" : "Save changes";
        DiscardBtn.IsVisible = dirty;
        FavBtn.IsEnabled = sel is not null;
        FavBtn.Classes.Set("on", sel is { IsFavorite: true });
        FavText.Text = sel is { IsFavorite: true } ? "Favorite" : "Add to favorites";

        LockBtn.IsVisible = sel is not null;
        LockBtn.IsEnabled = sel is { IsBuiltIn: false };
        LockIcon.Data = (Geometry)this.FindResource(sel is { IsLocked: true } ? "IconLock" : "IconUnlock")!;
        ToolTip.SetTip(LockBtn, sel is { IsBuiltIn: true } ? "Souls that come with TalkBuddy are always protected"
                              : sel is { IsUserLocked: true } ? "Unlock, so this soul can be deleted"
                              : "Lock, so this soul can't be deleted by accident");
        DeleteBtn.IsVisible = sel is not null;
        DeleteBtn.IsEnabled = sel is { IsLocked: false };
    }

    private void SetStatus(string text) => StatusText.Text = text;

    // ── Saving ───────────────────────────────────────────────────────────────

    /// <summary>Saves the open soul and returns it fresh from disk, or null (with a status message) when it can't.</summary>
    private SoulPreset? SaveCurrent()
    {
        var name   = NameBox.Text?.Trim() ?? "";
        var desc   = DescBox.Text?.Trim() ?? "";
        var author = AuthorBox.Text?.Trim() ?? "";
        var body   = PromptBox.Text?.TrimEnd() ?? "";

        if (name.Length == 0) { SetStatus("Give this soul a name first."); NameBox.Focus(); return null; }
        if (body.Trim().Length == 0) { SetStatus("Write a few words for this soul first: they're what TalkBuddy is told."); return null; }

        var editing = !_isNew && _selected is { IsBuiltIn: false } ? _selected : null;
        var oldName = editing?.Soul!.Name;

        // Saving a built-in soul makes a copy, so give the copy its own name.
        if (!_isNew && _selected is { IsBuiltIn: true } builtIn && name.Equals(builtIn.Soul!.Name, StringComparison.OrdinalIgnoreCase))
        {
            var candidate = $"{name} (custom)";
            for (var n = 2; _all.Any(c => c.Soul!.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)); n++)
                candidate = $"{name} (custom {n})";
            name = candidate;
        }

        if (_all.Any(c => !ReferenceEquals(c, editing) && c.Soul!.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus($"There's already a soul called {name}. Please pick a different name.");
            return null;
        }

        string destPath;
        if (editing is null)   // a new soul, or a copy of a built-in one
        {
            var safeStem = AppHelpers.ToSafeStem(name);
            var stem = safeStem;
            for (var n = 2; File.Exists(Path.Combine(_soulsDir, stem + ".md")) || SoulManager.IsBuiltInStem(stem); n++)
                stem = $"{safeStem}_{n}";
            destPath = Path.Combine(_soulsDir, stem + ".md");
        }
        else destPath = editing.Soul!.FilePath;

        try
        {
            Directory.CreateDirectory(_soulsDir);
            var text = SoulManager.BuildFileText(name, desc, author, _loadedVersion, body, _glow,
                                                 _forged ? ReadRecipe().ToFields() : null, _voice);
            File.WriteAllText(destPath, text, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Couldn't save: {ex.Message}");
            return null;
        }

        // Renamed: carry name-keyed settings over.
        if (oldName is not null && !oldName.Equals(name, StringComparison.Ordinal))
        {
            MigrateName(_favorites, oldName, name);
            MigrateName(_lockedSouls, oldName, name);
            _onRenamed?.Invoke(oldName, name);
            _onSave();
        }

        _isNew = false;
        MarkClean();
        RefreshList(name);
        SetStatus($"Saved {DisplayName(name)}.");
        return _selected?.Soul;
    }

    private static void MigrateName(List<string> list, string oldName, string newName)
    {
        var idx = list.FindIndex(x => x.Equals(oldName, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        // "Luna" to "luna" is the same soul: the entry is renamed, not dropped as a duplicate
        bool sameIgnoringCase = oldName.Equals(newName, StringComparison.OrdinalIgnoreCase);
        if (!sameIgnoringCase && list.Any(x => x.Equals(newName, StringComparison.OrdinalIgnoreCase))) list.RemoveAt(idx);
        else list[idx] = newName;
    }

    private void SaveBtn_Click(object? sender, RoutedEventArgs e) => SaveCurrent();

    private void DiscardBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_isNew) StartNewSoul();
        else if (_selected is not null) LoadCard(_selected);
        HighlightCurrent();
        SetStatus(_isNew ? "Rolled a fresh soul." : "Back to how it was.");
    }

    private void TalkBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_isNew || IsDirty())
        {
            if (SaveCurrent() is null) return;
        }
        if (_selected?.Soul is not { } soul) return;
        _result = soul;
        _closeConfirmed = true;
        Close(soul);
    }

    // ── Favorite / lock / delete / import ────────────────────────────────────

    private void FavBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_isNew || _selected?.Soul is not { } soul) return;
        _selected.IsFavorite = !_selected.IsFavorite;
        _favorites.RemoveAll(f => f.Equals(soul.Name, StringComparison.OrdinalIgnoreCase));
        if (_selected.IsFavorite) _favorites.Insert(0, soul.Name);
        _onSave();
        _selected.Refresh();
        ApplyFilter();       // favorites sort to the top
        HighlightCurrent();
        RefreshState();
    }

    private void LockBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_isNew || _selected is not { IsBuiltIn: false, Soul: { } soul } card) return;
        card.IsUserLocked = !card.IsUserLocked;
        _lockedSouls.RemoveAll(f => f.Equals(soul.Name, StringComparison.OrdinalIgnoreCase));
        if (card.IsUserLocked) _lockedSouls.Add(soul.Name);
        _onSave();
        card.Refresh();
        RefreshState();
        SetStatus(card.IsUserLocked ? "Locked." : "Unlocked.");
    }

    private async void DeleteBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_isNew || _selected is not { IsLocked: false, Soul: { } soul }) return;
        var shown = DisplayName(soul.Name);
        var where = OperatingSystem.IsWindows() ? " It goes to the Recycle Bin, so you can get it back from there." : "";
        if (await Ask($"Delete {shown}?{where} Your past conversations stay as they are.", "Delete", null, "Keep it") != "first") return;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!RecycleBin.TryDelete(soul.FilePath)) { SetStatus($"Couldn't delete {shown}. Is the file open somewhere else?"); return; }
            }
            else File.Delete(soul.FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Couldn't delete {shown}: {ex.Message}");
            return;
        }

        _favorites.RemoveAll(f => f.Equals(soul.Name, StringComparison.OrdinalIgnoreCase));
        _lockedSouls.RemoveAll(f => f.Equals(soul.Name, StringComparison.OrdinalIgnoreCase));
        _onRenamed?.Invoke(soul.Name, null);
        _onSave();
        MarkClean();
        RefreshList(null);
        SetStatus($"Deleted {shown}.");
    }

    private async void ImportBtn_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a soul file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Soul files") { Patterns = ["*.md"] },
                new FilePickerFileType("All files")  { Patterns = ["*.*"] },
            ],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;

        string content;
        try { content = await File.ReadAllTextAsync(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus($"Couldn't read that file: {ex.Message}"); return; }
        await ImportContentAsync(content, Path.GetFileName(path));
    }

    /// <summary>Adds a soul file's text to the library (shared by the file picker and the checks).</summary>
    internal async Task<bool> ImportContentAsync(string content, string originalFileName)
    {
        if (IsDirty() && !await ConfirmLeaveAsync()) return false;

        // Leading whitespace or a BOM is all we forgive; the loader needs "---" at the very start.
        var trimmed = content.TrimStart('﻿', ' ', '\t', '\r', '\n');
        var parsed = SoulManager.ParseText(trimmed);
        if (parsed is null) { SetStatus("That isn't a soul file: it needs a --- header with a name: line."); return false; }
        if (string.IsNullOrWhiteSpace(parsed.Name)) { SetStatus("That soul file has no name: line."); return false; }
        if (_all.Any(c => c.Soul!.Name.Equals(parsed.Name, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus($"There's already a soul called {parsed.Name}.");
            return false;
        }

        try
        {
            Directory.CreateDirectory(_soulsDir);
            var stem = AppHelpers.ToSafeStem(Path.GetFileNameWithoutExtension(originalFileName));
            var dest = Path.Combine(_soulsDir, stem + ".md");
            if (File.Exists(dest) || SoulManager.IsBuiltInStem(stem)) { SetStatus($"A soul file called {stem}.md is already there."); return false; }
            await File.WriteAllTextAsync(dest, trimmed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Couldn't import: {ex.Message}");
            return false;
        }

        MarkClean();
        RefreshList(parsed.Name);
        SetStatus($"Welcome, {DisplayName(parsed.Name)}.");
        return true;
    }

    // ── Say hello ────────────────────────────────────────────────────────────

    private void ResetSample()
    {
        SampleText.Text = _sayHello is null
            ? "Load a model in TalkBuddy and they can introduce themselves here."
            : "Press Say hello and they'll introduce themselves, using the model that's loaded in TalkBuddy. Unsaved words are used too, so you can try before you save.";
        SampleText.FontStyle = FontStyle.Italic;
        SampleText.Foreground = Res("TextMuted", Brushes.Gray);
    }

    private void ShowSample(string text, bool note)
    {
        SampleText.Text = text;
        SampleText.FontStyle = note ? FontStyle.Italic : FontStyle.Normal;
        SampleText.Foreground = note ? Res("TextMuted", Brushes.Gray) : Res("TextPrimary", Brushes.White);
    }

    private void CancelHello()
    {
        _helloCts?.Cancel();
        _helloCts = null;
        HelloText.Text = "Say hello";
        BigOrb.Mood = OrbMood.Idle;
    }

    private async void HelloBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_helloCts is not null) { CancelHello(); ShowSample("Stopped.", note: true); return; }
        if (_sayHello is null) { ResetSample(); return; }
        var prompt = PromptBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(prompt)) { ShowSample("Write a few words for this soul first.", note: true); return; }

        var cts = new CancellationTokenSource();
        _helloCts = cts;
        HelloText.Text = "Stop";
        BigOrb.Mood = OrbMood.Thinking;
        ShowSample("...", note: true);

        var sb = new StringBuilder();
        bool finished = false;
        void OnToken(string t) => Dispatcher.UIThread.Post(() =>
        {
            if (finished || !ReferenceEquals(_helloCts, cts)) return;
            sb.Append(t);
            ShowSample(sb.ToString().TrimStart(), note: false);
            BigOrb.Mood = OrbMood.Speaking;
        });

        try
        {
            var final = (await _sayHello(prompt, OnToken, cts.Token)).Trim();
            finished = true;
            if (ReferenceEquals(_helloCts, cts))
            {
                if (final.Length > 0) ShowSample(final, note: false);
                else if (sb.Length == 0) ShowSample("They didn't say anything that time. Try again, or try a different model.", note: true);
            }
        }
        catch (OperationCanceledException) { finished = true; }
        catch (Exception ex)
        {
            finished = true;
            if (ReferenceEquals(_helloCts, cts)) ShowSample(ex.Message, note: true);
        }
        finally
        {
            if (ReferenceEquals(_helloCts, cts))
            {
                _helloCts = null;
                HelloText.Text = "Say hello";
                BigOrb.Mood = OrbMood.Idle;
            }
            cts.Dispose();
        }
    }

    // ── Questions over the window ────────────────────────────────────────────

    /// <summary>Shows a question card; returns "first", "second" or "cancel".</summary>
    private Task<string> Ask(string text, string first, string? second, string cancel)
    {
        _ask?.TrySetResult("cancel");
        _ask = new TaskCompletionSource<string>();
        AskText.Text = text;
        AskFirstBtn.Content = first;
        AskSecondBtn.Content = second;
        AskSecondBtn.IsVisible = second is not null;
        AskCancelBtn.Content = cancel;
        AskScrim.IsVisible = true;
        AskCancelBtn.Focus();
        return _ask.Task;
    }

    private void AskBtn_Click(object? sender, RoutedEventArgs e)
    {
        AskScrim.IsVisible = false;
        var tcs = _ask;
        _ask = null;
        tcs?.TrySetResult((sender as Button)?.Tag as string ?? "cancel");
    }

    /// <summary>Unsaved changes: save, discard or stay. True when it's fine to move on.</summary>
    private async Task<bool> ConfirmLeaveAsync()
    {
        var name = NameBox.Text?.Trim() is { Length: > 0 } n ? DisplayName(n) : "this soul";
        var choice = await Ask($"You've changed {name} and haven't saved it yet.", "Save changes", "Discard", "Keep editing");
        if (choice == "first") return SaveCurrent() is not null;
        return choice == "second";
    }

    private void BackBtn_Click(object? sender, RoutedEventArgs e) => Close(null);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closeConfirmed && IsDirty())
        {
            e.Cancel = true;
            if (_ask is null) _ = ConfirmCloseAsync();
            return;
        }
        StopRolling();
        CancelHello();
        base.OnClosing(e);
    }

    private async Task ConfirmCloseAsync()
    {
        if (!await ConfirmLeaveAsync()) return;
        _closeConfirmed = true;
        Close(_result);
    }
}
