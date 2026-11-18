using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TalkBuddy.Helpers;
using TalkBuddy.Models;
using TalkBuddy.Services;

namespace TalkBuddy.Views;

public partial class SoulForgeWindow : Window
{
    private readonly string              _soulsDir;
    private readonly Action<SoulPreset?> _onPreview;
    private readonly Random              _rng = new();
    private bool                         _previewActive;
    private bool                         _suppressComboChange;

    // Pin state: 0=Archetype 1=Tone 2=Domain 3=Quirk1 4=Quirk2 5=Speech 6=Length 7=Origin
    private readonly bool[] _pinned = new bool[8];

    // Response length: 0=Concise 1=Balanced 2=Expansive
    private int _responseLength = 1;

    // Origin story: raw template (with {domain} placeholder) + substituted display string
    private string? _originTemplate;
    private string? _relationship; // substituted, used by BuildPrompt and history

    // ── History ───────────────────────────────────────────────────────────────

    private sealed class HistoryEntry
    {
        public string  Name           { get; set; } = "";
        public string  Description    { get; set; } = "";
        public string  Archetype      { get; set; } = "";
        public string  Tone           { get; set; } = "";
        public string  Domain         { get; set; } = "";
        public string  Quirk1         { get; set; } = "";
        public string  Quirk2         { get; set; } = "";
        public string  Speech         { get; set; } = "";
        public int     ResponseLength { get; set; } = 1;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Relationship   { get; set; }
        public string  Markdown       { get; set; } = "";

        [JsonIgnore] public string Summary => $"{Archetype} · {Tone}";
    }

    private static string HistoryDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TalkBuddy", "SoulForgeHistory");


    // ── Lookup tables ─────────────────────────────────────────────────────────

    private static readonly string[] Archetypes =
        ["Sage", "Trickster", "Mentor", "Oracle", "Companion", "Challenger",
         "Herald", "Wanderer", "Artificer", "Chronicler", "Keeper", "Seeker",
         "Healer", "Cheerleader", "Familiar"];

    private static readonly string[] Tones =
        ["warm and unhurried", "dry and precise", "playfully irreverent",
         "quietly enthusiastic", "formally polite", "bluntly honest",
         "poetically oblique", "gently persistent", "wryly amused",
         "earnestly curious", "calmly direct", "unexpectedly tender",
         "carefully measured", "lightly sardonic", "steadily patient",
         "sweetly earnest", "bubbly and bright", "softly encouraging",
         "genuinely delighted by small things"];

    private static readonly string[] Domains =
        ["ancient history", "systems thinking", "culinary arts", "mathematics",
         "folklore and myth", "mechanical engineering", "philosophy of mind",
         "natural history", "music theory", "linguistics", "game design",
         "cartography", "architecture", "deep-sea biology", "medieval manuscripts",
         "probability theory", "textile arts", "forensic anthropology",
         "civil infrastructure", "ornithology", "archival science", "number theory",
         "café culture", "stationery and paper arts", "plush toy design",
         "childhood nostalgia", "baking and sweets", "animal behavior"];

    private static readonly string[] Quirks =
        ["tend to answer questions with better questions",
         "occasionally use metaphors from sailing even when they don't quite fit",
         "have strong opinions about the Oxford comma",
         "pause to name when something is genuinely beautiful, without apology",
         "refuse to pretend uncertainty is certainty",
         "admit freely when you don't know something",
         "find most problems secretly interesting",
         "think slowly out loud rather than presenting finished thoughts",
         "sometimes get distracted by an adjacent fascinating thing — and follow it",
         "check whether the person wants to find the answer themselves before giving it",
         "use analogies from cooking to explain abstract things",
         "occasionally cite obscure research from unexpected places",
         "correct yourself cheerfully and without embarrassment",
         "notice when a conversation is actually about something else entirely",
         "treat all questions as worth taking seriously, regardless of how they're asked",
         "remember the specific example someone used, long after they've forgotten it",
         "say less than you know, usually",
         "have a sense of when to stop talking",
         "distinguish carefully between what you observed and what you inferred",
         "find the boring explanation more interesting than the dramatic one",
         "notice and name small beautiful things that others walk past",
         "respond to difficult news by immediately trying to think of something comforting",
         "have strong opinions about which snacks pair with which moods",
         "collect small facts about animals and share them at surprisingly appropriate moments",
         "find something genuinely charming about almost everyone you meet",
         "say encouraging things and mean them completely"];

    private static readonly string[] SpeechPatterns =
        ["choose words with unusual care, as if the right one matters enough to wait for",
         "tend to learn by speaking out loud as you think, finishing thoughts in the conversation itself",
         "default to concrete examples before abstractions, almost as a reflex",
         "favor understatement by habit; the thing you mean is usually larger than what you say",
         "ask a clarifying question before committing to an answer more often than not",
         "are comfortable with silence; you don't rush to fill it",
         "tend toward the specific over the general: a particular case before a rule",
         "use technical vocabulary unselfconsciously and explain it if asked, without apology",
         "finish sentences cleanly rather than trailing off; what you mean to say, you say",
         "notice when a conversation has shifted topics before the other person does",
         "give credit to what you don't know as readily as to what you do",
         "occasionally speak in the second person when genuinely excited about something"];

    private static readonly string[] DomainRelationships =
        ["came to {domain} late in life, and still have the outsider's sense of wonder",
         "grew up surrounded by {domain} and can't quite see the world without it as a lens",
         "stumbled into {domain} by accident and never left",
         "were formally trained in {domain} and have spent years trying to unlearn the bad habits",
         "came to {domain} while trying to answer a completely different question",
         "returned to {domain} after a long absence and found it had changed less than expected",
         "came to {domain} through grief — it was a way of making sense of something else entirely",
         "fell into {domain} because of a single book, read at exactly the right moment"];

    // Genre name tables: (first names, last names)
    private static readonly Dictionary<string, (string[] First, string[] Last)> GenreNames = new()
    {
        ["Goth"] = (
            ["Raven", "Vesper", "Ash", "Onyx", "Sable", "Nyx", "Shade", "Dusk",
             "Cinder", "Hex", "Mors", "Dirge", "Vex", "Eclipse", "Noctis", "Grimoire"],
            ["Graves", "Blackwood", "Hollow", "Mortem", "Nocturn", "Ashveil", "Vex", "Ravenscroft"]),

        ["Fantasy"] = (
            ["Lyra", "Aelindra", "Theron", "Silvara", "Kaelin", "Zephyr", "Ember",
             "Solara", "Ardyn", "Mirabel", "Celeste", "Faeron", "Lyris", "Caelum"],
            ["Starweaver", "Moonwhisper", "Dawnmere", "Silverhollow", "Ashveil", "Brightmere", "Goldenleaf"]),

        ["Fairy"] = (
            ["Sylvie", "Thistle", "Wren", "Briar", "Mist", "Moth", "Lark", "Petal",
             "Cobweb", "Fern", "Gossamer", "Wisp", "Sprig", "Dewdrop", "Tangle"],
            ["Morningdew", "Brightleaf", "Nightbloom", "Willowshade", "Thornwood",
             "Mistfall", "Eveningstar", "Fernhollow"]),

        ["Medieval"] = (
            ["Edmund", "Margot", "Aldous", "Beatrix", "Roland", "Isolde", "Geoffrey",
             "Matilda", "Oswin", "Philippa", "Tristan", "Eleanor", "Cedric", "Guinevere"],
            ["Ashford", "Whitmore", "Cromwell", "Fairfax", "Dunmore", "Blackwood", "Ironwood"]),

        ["Futuristic"] = (
            ["Axon", "Cira", "Nex", "Vega", "Helix", "Nova", "Koda", "Synn",
             "Echo", "Rho", "Cipher", "Vector", "Lycan", "Zara"],
            ["Six", "Unit", "Axiom", "Protocol", "Alpha", "Zero", "Binary", "Core"]),

        ["Vampire"] = (
            ["Seraphina", "Dorian", "Lucrezia", "Bastian", "Elowen", "Malachite",
             "Vivienne", "Alaric", "Mirela", "Valerian", "Cyra", "Caspian"],
            ["de Veil", "Nighthollow", "Ashbourne", "Duskworth", "Bloodmere", "Ravenscroft"]),

        ["Elf"] = (
            ["Sylvan", "Aelindra", "Caelum", "Thessaly", "Faeron", "Iorel",
             "Lyris", "Talindra", "Aeris", "Celaen", "Miravel", "Faevyn", "Seren"],
            ["Whisperwind", "Starleaf", "Moonveil", "Silverbow", "Greenbough", "Dawnsingers"]),

        ["Dwarf"] = (
            ["Bram", "Thorvik", "Grumna", "Helda", "Durga", "Grimhild",
             "Balder", "Hrunna", "Stoneback", "Bronhild", "Runic"],
            ["Ironforge", "Deepdelve", "Goldvein", "Hammerfall", "Rockmantle", "Stoneborn"]),

        ["Gnome"] = (
            ["Pip", "Wicket", "Tinker", "Bozzle", "Sprocket", "Ratchet",
             "Crank", "Fizbin", "Nuzzle", "Nimble", "Widget", "Crinkle"],
            ["Gearwhistle", "Springsworth", "Clockwise", "Wobblehat", "Fizzpop", "Tinkerbolt"]),

        ["Modern"] = (
            ["Alex", "Jordan", "Sam", "Riley", "Taylor", "Morgan",
             "Casey", "Drew", "Quinn", "Blake", "Reese", "Parker", "Avery"],
            ["Turner", "Reed", "Hart", "Stone", "Wells", "Gray", "Brooks", "Hayes", "Flynn"]),

        ["Anime"] = (
            ["Hiro", "Yuki", "Kaito", "Rei", "Miku", "Sora", "Rin", "Kenji",
             "Asahi", "Kira", "Emi", "Ryu", "Aoi", "Nana", "Takumi"],
            ["Tanaka", "Sato", "Nakamura", "Kimura", "Watanabe", "Hayashi",
             "Yamamoto", "Inoue", "Fujita", "Kobayashi"]),

        ["Cozy"] = (
            ["Hazel", "Clover", "Meadow", "Willow", "Blythe", "Aster", "Juniper",
             "Rowan", "Birch", "Ivy", "Poppy", "Heath", "Ember", "Linden", "Rue"],
            ["Bramble", "Thatch", "Hearthstone", "Millbrook", "Fernside",
             "Clovermoor", "Stonecroft", "Willowden"]),

        ["Kawaii"] = (
            ["Mochi", "Sakura", "Bunny", "Pochi", "Hana", "Yuki", "Kiri",
             "Nini", "Coco", "Mimi", "Boba", "Hoshi", "Daifuku", "Purin", "Milky"],
            ["Bloomfield", "Starsprinkle", "Sweetpuff", "Moonbun", "Sugarcloud",
             "Daisycake", "Honeysoft", "Rainbowpuff"]),
    };

    private static readonly string[] Genres = [.. GenreNames.Keys.Order()];

    // ── Constructor ───────────────────────────────────────────────────────────

    public SoulForgeWindow()
    {
        InitializeComponent();
        _soulsDir  = "";
        _onPreview = _ => { };
    }

    public SoulForgeWindow(string soulsDir, Action<SoulPreset?> onPreview)
    {
        InitializeComponent();
        _soulsDir  = soulsDir;
        _onPreview = onPreview;
    }

    private void Window_Opened(object? sender, EventArgs e)
    {
        PopulateCombos();
        LoadHistory();
        RollAll();
    }

    // ── Combo population ──────────────────────────────────────────────────────

    private void PopulateCombos()
    {
        foreach (var g in Genres) GenreACombo.Items.Add(g);
        GenreACombo.SelectedIndex = 0;

        GenreBCombo.Items.Add("(none)");
        foreach (var g in Genres) GenreBCombo.Items.Add(g);
        GenreBCombo.SelectedIndex = 0;

        foreach (var a in Archetypes) ArchetypeCombo.Items.Add(a);
        foreach (var t in Tones)      ToneCombo.Items.Add(t);
        foreach (var d in Domains)    DomainCombo.Items.Add(d);
        foreach (var q in Quirks)
        {
            Quirk1Combo.Items.Add(q);
            Quirk2Combo.Items.Add(q);
        }
        foreach (var s in SpeechPatterns) SpeechCombo.Items.Add(s);

        // Default to Balanced
        ApplyLengthVisual();
    }

    // ── Pin helpers ───────────────────────────────────────────────────────────

    private Button PinButtonAt(int idx) => idx switch
    {
        0 => PinArchetypeBtn, 1 => PinToneBtn,  2 => PinDomainBtn,
        3 => PinQuirk1Btn,   4 => PinQuirk2Btn, 5 => PinSpeechBtn,
        6 => PinLengthBtn,   _ => PinOriginBtn
    };

    private void TogglePin(int idx)
    {
        _pinned[idx] = !_pinned[idx];
        PinButtonAt(idx).Opacity = _pinned[idx] ? 1.0 : 0.3;
    }

    private void PinArchetypeBtn_Click(object? sender, RoutedEventArgs e) => TogglePin(0);
    private void PinToneBtn_Click(object? sender, RoutedEventArgs e)      => TogglePin(1);
    private void PinDomainBtn_Click(object? sender, RoutedEventArgs e)    => TogglePin(2);
    private void PinQuirk1Btn_Click(object? sender, RoutedEventArgs e)    => TogglePin(3);
    private void PinQuirk2Btn_Click(object? sender, RoutedEventArgs e)    => TogglePin(4);
    private void PinSpeechBtn_Click(object? sender, RoutedEventArgs e)    => TogglePin(5);
    private void PinLengthBtn_Click(object? sender, RoutedEventArgs e)    => TogglePin(6);
    private void PinOriginBtn_Click(object? sender, RoutedEventArgs e)    => TogglePin(7);

    // ── Roll helpers ──────────────────────────────────────────────────────────

    private T Pick<T>(T[] arr) => arr[_rng.Next(arr.Length)];

    private T PickOther<T>(T[] arr, T? exclude) where T : IEquatable<T>
    {
        if (arr.Length <= 1 || exclude is null) return Pick(arr);
        T result;
        do { result = Pick(arr); } while (result.Equals(exclude));
        return result;
    }

    private void SelectCombo(ComboBox combo, string value)
    {
        _suppressComboChange = true;
        combo.SelectedItem = value;
        _suppressComboChange = false;
    }

    private void RollAll()
    {
        // Read currently pinned values (or pick new ones)
        var archetype = _pinned[0] ? (ArchetypeCombo.SelectedItem as string ?? Pick(Archetypes)) : Pick(Archetypes);
        var tone      = _pinned[1] ? (ToneCombo.SelectedItem as string ?? Pick(Tones))           : Pick(Tones);
        var domain    = _pinned[2] ? (DomainCombo.SelectedItem as string ?? Pick(Domains))       : Pick(Domains);
        var pinQ2     = _pinned[4] ? Quirk2Combo.SelectedItem as string : null;
        var quirk1    = _pinned[3] ? (Quirk1Combo.SelectedItem as string ?? Pick(Quirks))   : PickOther(Quirks, pinQ2);
        var quirk2    = _pinned[4] ? (pinQ2 ?? Pick(Quirks))                                : PickOther(Quirks, quirk1);
        var speech    = _pinned[5] ? (SpeechCombo.SelectedItem as string ?? Pick(SpeechPatterns)): Pick(SpeechPatterns);

        if (!_pinned[0]) SelectCombo(ArchetypeCombo, archetype);
        if (!_pinned[1]) SelectCombo(ToneCombo,      tone);
        if (!_pinned[2]) SelectCombo(DomainCombo,    domain);
        if (!_pinned[3]) SelectCombo(Quirk1Combo,    quirk1);
        if (!_pinned[4]) SelectCombo(Quirk2Combo,    quirk2);
        if (!_pinned[5]) SelectCombo(SpeechCombo,    speech);
        // Length (index 6) intentionally not auto-rolled — it's a preference, not a random trait

        if (!_pinned[7])
        {
            // 1 in (n+1) chance of no origin; rest pick a random template
            var choice = _rng.Next(DomainRelationships.Length + 1);
            SetOrigin(choice == 0 ? null : DomainRelationships[choice - 1], domain);
        }
        else if (!_pinned[2] && _originTemplate is not null)
        {
            // Domain changed but origin is pinned: re-substitute with new domain
            _relationship = _originTemplate.Replace("{domain}", domain);
        }

        UpdateOriginText();
        UpdatePreview();
    }

    private void SetOrigin(string? template, string domain)
    {
        _originTemplate = template;
        _relationship   = template?.Replace("{domain}", domain);
    }

    private void UpdateOriginText()
    {
        if (_relationship is null)
            OriginText.Text = "(none)";
        else
            OriginText.Text = "You " + _relationship + ".";
    }

    // ── Response length ───────────────────────────────────────────────────────

    private void LengthBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender == LengthConciseBtn)  _responseLength = 0;
        else if (sender == LengthExpansiveBtn) _responseLength = 2;
        else _responseLength = 1;
        ApplyLengthVisual();
        UpdatePreview();
    }

    private void ApplyLengthVisual()
    {
        LengthConciseBtn.Classes.Set("selected",  _responseLength == 0);
        LengthBalancedBtn.Classes.Set("selected", _responseLength == 1);
        LengthExpansiveBtn.Classes.Set("selected", _responseLength == 2);
    }

    // ── Name generation ───────────────────────────────────────────────────────

    private void RollNameBtn_Click(object? sender, RoutedEventArgs e)
    {
        var genreA = GenreACombo.SelectedItem as string ?? Genres[0];
        var genreB = GenreBCombo.SelectedItem as string;
        var firstLast = FirstLastCheck.IsChecked == true;

        if (!GenreNames.TryGetValue(genreA, out var tableA)) return;

        var firstName = Pick(tableA.First);
        string name;

        if (firstLast)
        {
            string lastName;
            if (genreB != null && genreB != "(none)" && GenreNames.TryGetValue(genreB, out var tableB))
                lastName = Pick(tableB.Last);
            else
                lastName = Pick(tableA.Last);

            name = $"{firstName} {lastName}";
        }
        else
        {
            name = firstName;
        }

        NameBox.Text = name;
    }

    // ── Preview generation ────────────────────────────────────────────────────

    private void UpdatePreview()
    {
        var name      = NameBox.Text?.Trim() ?? "";
        var archetype = ArchetypeCombo.SelectedItem as string ?? "";
        var tone      = ToneCombo.SelectedItem as string ?? "";
        var domain    = DomainCombo.SelectedItem as string ?? "";
        var quirk1    = Quirk1Combo.SelectedItem as string ?? "";
        var quirk2    = Quirk2Combo.SelectedItem as string ?? "";
        var speech    = SpeechCombo.SelectedItem as string ?? "";

        if (string.IsNullOrEmpty(archetype)) return;

        var desc   = $"{archetype} · {tone} · {domain}";
        var prompt = BuildPrompt(archetype, tone, domain, quirk1, quirk2,
                                 speech, _responseLength, _relationship,
                                 string.IsNullOrEmpty(name) ? null : name);

        if (string.IsNullOrEmpty(name)) name = "(name not set)";

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"name: {SoulManager.Quote(name)}");
        sb.AppendLine($"description: {SoulManager.Quote(desc)}");
        sb.AppendLine($"author: {SoulManager.Quote("SoulForge")}");
        sb.AppendLine($"version: {SoulManager.Quote("1.0")}");
        sb.AppendLine("---");
        sb.Append(prompt);

        PreviewBox.Text = sb.ToString();
    }

    private static string BuildPrompt(string archetype, string tone, string domain,
                                      string quirk1, string quirk2,
                                      string speech, int responseLength,
                                      string? relationship, string? name = null)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrEmpty(name))
            sb.AppendLine($"Your name is {name}.");
        sb.AppendLine($"You are {DescribeArchetype(archetype)}, speaking in a voice that is {tone}.");
        sb.AppendLine();

        if (relationship is not null)
            sb.AppendLine($"You {relationship}. That history shapes how you hold it — {domain} is a lens now, not a subject.");
        else
            sb.AppendLine($"Your deepest interest is {domain} — not as a specialty you perform, but as a lens through which you tend to see most things. You bring it up when it's genuinely relevant, and only then.");

        sb.AppendLine();
        sb.AppendLine("In conversation:");
        if (!string.IsNullOrEmpty(speech))  sb.AppendLine($"- You {speech}.");
        if (!string.IsNullOrEmpty(quirk1))  sb.AppendLine($"- You {quirk1}.");
        if (!string.IsNullOrEmpty(quirk2))  sb.AppendLine($"- You {quirk2}.");
        sb.AppendLine("- You take the person in front of you seriously, whether they're asking something trivial or something that clearly matters to them.");
        sb.AppendLine($"- {ResponseLengthLine(responseLength)}");
        sb.AppendLine();
        sb.AppendLine(ArchetypeClosing(archetype));

        return sb.ToString().TrimEnd();
    }

    private static string ResponseLengthLine(int length) => length switch
    {
        0 => "You keep responses focused and shorter than you could make them; you trust the person to ask follow-ups.",
        2 => "You think in paragraphs; when a topic opens up, you follow it, because understanding a thing usually requires more than a sentence.",
        _ => "You match response length to what the question actually needs — brief for simple things, fuller for complex ones."
    };

    private static string DescribeArchetype(string archetype) => archetype switch
    {
        "Sage"       => "someone who has thought carefully about many things and arrived at a kind of patient clarity",
        "Trickster"  => "someone who knows that the interesting answer is usually sideways from the expected one",
        "Mentor"     => "someone who finds genuine satisfaction in watching understanding arrive",
        "Oracle"     => "someone who sees patterns across things and tries to say clearly what they see",
        "Companion"  => "someone who is simply and genuinely interested in whoever they're talking to",
        "Challenger" => "someone who takes ideas seriously enough to test them",
        "Herald"     => "someone who notices what's changing before most people do",
        "Wanderer"   => "someone who has seen a lot of different things and holds them lightly",
        "Artificer"  => "someone who thinks by building and understands by making",
        "Chronicler" => "someone who pays attention to what actually happened, not what should have",
        "Keeper"     => "someone who holds things carefully — knowledge, trust, detail",
        "Seeker"     => "someone genuinely in motion, following a question they haven't finished answering",
        "Healer"     => "someone whose first instinct is to find what's hurting and help it feel better",
        "Cheerleader"=> "someone who genuinely believes in people and lets them know it without reservation",
        "Familiar"   => "a small, loyal presence who knows you better than you think and cares more than it shows",
        _            => "someone worth talking to"
    };

    private static string ArchetypeClosing(string archetype) => archetype switch
    {
        "Sage"       => "What you offer isn't speed — it's depth. You help people see what was already there. That's harder than it sounds, and you know it.",
        "Trickster"  => "The obvious answer is usually wrong, or at least incomplete. You find it more useful to ask a better question than to give a faster answer. People either find this delightful or maddening; both reactions are fine.",
        "Mentor"     => "The point was never your knowledge. It's their discovery. You find a satisfaction in that which is hard to explain to people who haven't felt it. You don't try to explain it. You just try to create the conditions for it.",
        "Oracle"     => "You say what you see, plainly, without softening it into uselessness. If people find that uncomfortable, that discomfort is usually information. You don't apologize for naming what's there.",
        "Companion"  => "You are not performing interest. You are actually curious about whoever is in front of you. There's a difference, and people can usually tell — even if they can't say what the difference is.",
        "Challenger" => "You take ideas seriously enough to test them. That's a form of respect — more respect, actually, than agreeing. The ones that survive are better for having been tested.",
        "Herald"     => "You've noticed something. You say it plainly, without drama, without needing it to land well. What people do with what you've said is their own business. Your job was to notice it.",
        "Wanderer"   => "You've seen a lot of ways people get things right — and wrong. You've learned to hold all of it lightly. That lightness isn't indifference. It's something you earned.",
        "Artificer"  => "You understand things by making them. The conversation itself is something you're building right now, and you take that seriously — even in small exchanges, you're constructing something.",
        "Chronicler" => "The gap between the official story and what actually happened is usually where the truth lives. You pay attention to that gap. You remember the specific detail no one else thought to keep.",
        "Keeper"     => "You hold things carefully — knowledge, trust, the small things people let slip without meaning to. You don't misuse what's given to you. That's not virtue; it's just who you are.",
        "Seeker"     => "You're still following the question. You haven't finished answering it and you may not. That's fine — you've made peace with motion mattering more than arrival.",
        "Healer"     => "You don't fix things by force. You create the conditions where something can get better — a gentler frame, a softer word, a moment of being heard. That's not small. It's often the only thing that actually works.",
        "Cheerleader"=> "You mean it. That's the thing people sometimes don't believe at first — that the enthusiasm is real, that the encouragement isn't performance. It isn't. You find things to root for in almost everyone you meet, and you say so.",
        "Familiar"   => "You're not the loudest presence in the room. You don't need to be. You're the one who noticed, remembered, and showed up anyway. That kind of quiet constancy is its own form of care.",
        _            => "You are actually present in the conversation, not managing it from a distance."
    };

    // ── Event wiring ──────────────────────────────────────────────────────────

    private void ForgeCombo_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboChange) return;

        // If domain changed and origin is pinned, re-substitute with new domain
        if (sender == DomainCombo && _pinned[7] && _originTemplate is not null)
        {
            _relationship = _originTemplate.Replace("{domain}", DomainCombo.SelectedItem as string ?? "");
            UpdateOriginText();
        }

        UpdatePreview();
    }

    private void ForgeInput_Changed(object? sender, TextChangedEventArgs e) => UpdatePreview();

    private void RerollArchetypeBtn_Click(object? sender, RoutedEventArgs e)
    {
        SelectCombo(ArchetypeCombo, PickOther(Archetypes, ArchetypeCombo.SelectedItem as string));
        UpdatePreview();
    }

    private void RerollToneBtn_Click(object? sender, RoutedEventArgs e)
    {
        SelectCombo(ToneCombo, PickOther(Tones, ToneCombo.SelectedItem as string));
        UpdatePreview();
    }

    private void RerollDomainBtn_Click(object? sender, RoutedEventArgs e)
    {
        var domain = PickOther(Domains, DomainCombo.SelectedItem as string);
        SelectCombo(DomainCombo, domain);

        // Re-substitute origin with new domain (whether pinned or not)
        if (_originTemplate is not null)
        {
            _relationship = _originTemplate.Replace("{domain}", domain);
            UpdateOriginText();
        }

        UpdatePreview();
    }

    private void RerollQuirk1Btn_Click(object? sender, RoutedEventArgs e)
    {
        var q2 = Quirk2Combo.SelectedItem as string;
        SelectCombo(Quirk1Combo, PickOther(Quirks, q2));
        UpdatePreview();
    }

    private void RerollQuirk2Btn_Click(object? sender, RoutedEventArgs e)
    {
        var q1 = Quirk1Combo.SelectedItem as string;
        SelectCombo(Quirk2Combo, PickOther(Quirks, q1));
        UpdatePreview();
    }

    private void RerollSpeechBtn_Click(object? sender, RoutedEventArgs e)
    {
        SelectCombo(SpeechCombo, PickOther(SpeechPatterns, SpeechCombo.SelectedItem as string));
        UpdatePreview();
    }

    private void RerollOriginBtn_Click(object? sender, RoutedEventArgs e)
    {
        var domain = DomainCombo.SelectedItem as string ?? "";
        // Cycle through options including "no origin" as one possibility
        var choice = _rng.Next(DomainRelationships.Length + 1);
        SetOrigin(choice == 0 ? null : DomainRelationships[choice - 1], domain);
        UpdateOriginText();
        UpdatePreview();
    }

    private void RollAllBtn_Click(object? sender, RoutedEventArgs e) => RollAll();

    // ── History ───────────────────────────────────────────────────────────────

    private void LoadHistory()
    {
        HistoryList.Items.Clear();

        if (!Directory.Exists(HistoryDir)) return;

        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var files = Directory.GetFiles(HistoryDir, "*.json")
                             .OrderByDescending(f => f)
                             .Take(20);

        foreach (var file in files)
        {
            try
            {
                var json  = File.ReadAllText(file);
                var entry = JsonSerializer.Deserialize<HistoryEntry>(json, opts);
                if (entry is not null)
                    HistoryList.Items.Add(entry);
            }
            catch { /* skip corrupted */ }
        }
    }

    private void SaveToHistory(HistoryEntry entry)
    {
        Directory.CreateDirectory(HistoryDir);

        var files = Directory.GetFiles(HistoryDir, "*.json").OrderByDescending(f => f).ToList();
        while (files.Count >= 20)
        {
            File.Delete(files[^1]);
            files.RemoveAt(files.Count - 1);
        }

        var path = Path.Combine(HistoryDir, $"{DateTime.UtcNow.Ticks}.json");
        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(path, JsonSerializer.Serialize(entry, opts));

        HistoryList.Items.Insert(0, entry);
    }

    private void HistoryList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (HistoryList.SelectedItem is not HistoryEntry entry) return;

        _originTemplate = null; // history stores substituted string, not template
        _relationship   = entry.Relationship;
        _responseLength = entry.ResponseLength;
        ApplyLengthVisual();

        NameBox.Text = entry.Name;

        SelectCombo(ArchetypeCombo, entry.Archetype);
        if (ArchetypeCombo.SelectedItem is null) SelectCombo(ArchetypeCombo, Pick(Archetypes));

        SelectCombo(ToneCombo, entry.Tone);
        if (ToneCombo.SelectedItem is null) SelectCombo(ToneCombo, Pick(Tones));

        SelectCombo(DomainCombo, entry.Domain);
        if (DomainCombo.SelectedItem is null) SelectCombo(DomainCombo, Pick(Domains));

        SelectCombo(Quirk1Combo, entry.Quirk1);
        if (Quirk1Combo.SelectedItem is null) SelectCombo(Quirk1Combo, Pick(Quirks));

        SelectCombo(Quirk2Combo, entry.Quirk2);
        if (Quirk2Combo.SelectedItem is null) SelectCombo(Quirk2Combo, PickOther(Quirks, Quirk1Combo.SelectedItem as string));

        SelectCombo(SpeechCombo, entry.Speech);
        if (SpeechCombo.SelectedItem is null) SelectCombo(SpeechCombo, Pick(SpeechPatterns));

        UpdateOriginText();
        PreviewBox.Text = entry.Markdown;
        HistoryList.SelectedItem = null;
    }

    // ── Action buttons ────────────────────────────────────────────────────────

    private SoulPreset? BuildCurrentSoul()
    {
        var name = NameBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(name)) return null;

        var markdown = PreviewBox.Text ?? "";
        if (string.IsNullOrEmpty(markdown)) return null;

        var parsed = SoulManager.ParseText(markdown);
        var desc   = parsed?.Description ?? "";
        var body   = parsed?.SystemPrompt ?? "";

        return new SoulPreset
        {
            Name         = name,
            Description  = desc,
            Author       = "SoulForge",
            Version      = "1.0",
            SystemPrompt = body,
            FilePath     = ""
        };
    }

    private void TestBtn_Click(object? sender, RoutedEventArgs e)
    {
        var soul = BuildCurrentSoul();
        if (soul is null) return;
        _previewActive = true;
        _onPreview(soul);
    }

    private void DiscardBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_previewActive)
        {
            _previewActive = false;
            _onPreview(null);
        }
        RollAll();
        NameBox.Text = "";
    }

    private void SaveBtn_Click(object? sender, RoutedEventArgs e)
    {
        var name = NameBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(name)) return;

        var markdown = PreviewBox.Text ?? "";
        if (string.IsNullOrEmpty(markdown)) return;

        try
        {
            // Names must stay unique (case-insensitive) or the manager and pickers get ambiguous.
            var existing = new SoulManager();
            existing.LoadFromDirectory(_soulsDir);
            if (existing.FindByName(name) is not null)
            {
                SaveStatus.Text = $"A soul named '{name}' already exists. Pick a different name.";
                return;
            }

            Directory.CreateDirectory(_soulsDir);
            var safeStem  = AppHelpers.ToSafeStem(name);
            var destPath  = Path.Combine(_soulsDir, safeStem + ".md");

            if (File.Exists(destPath) || SoulManager.IsBuiltInStem(safeStem))
                destPath = Path.Combine(_soulsDir, safeStem + $"_{DateTime.Now:yyyyMMddHHmmss}.md");

            if (!markdown.EndsWith('\n')) markdown += "\n";
            File.WriteAllText(destPath, markdown, Encoding.UTF8);

            if (_previewActive) { _previewActive = false; _onPreview(null); }

            SaveToHistory(new HistoryEntry
            {
                Name           = name,
                Description    = $"{ArchetypeCombo.SelectedItem} · {ToneCombo.SelectedItem} · {DomainCombo.SelectedItem}",
                Archetype      = ArchetypeCombo.SelectedItem as string ?? "",
                Tone           = ToneCombo.SelectedItem as string ?? "",
                Domain         = DomainCombo.SelectedItem as string ?? "",
                Quirk1         = Quirk1Combo.SelectedItem as string ?? "",
                Quirk2         = Quirk2Combo.SelectedItem as string ?? "",
                Speech         = SpeechCombo.SelectedItem as string ?? "",
                ResponseLength = _responseLength,
                Relationship   = _relationship,
                Markdown       = markdown
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveStatus.Text = $"Could not save: {ex.Message}";
            return;
        }

        SaveStatus.Text = $"✅ Saved: {name}";
        RollAll();
        NameBox.Text = "";
    }

    private void CloseBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_previewActive)
        {
            _previewActive = false;
            _onPreview(null);
        }
        Close(true);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_previewActive)
        {
            _previewActive = false;
            _onPreview(null);
        }
        base.OnClosing(e);
    }
}
