using System.Text;

namespace TalkBuddy.Services;

/// <summary>
/// One rolled personality from the Soul Forge. <see cref="Origin"/> is the backstory sentence with the
/// interest already filled in (null = no backstory); <see cref="Length"/> is 0 short, 1 balanced, 2 long.
/// </summary>
public sealed record SoulRecipe(string Archetype, string Tone, string Domain, string Quirk1, string Quirk2,
                                string Speech, int Length, string? Origin)
{
    // Frontmatter keys (written as forge_<key>). Keep these names stable: saved souls depend on them.
    public IReadOnlyDictionary<string, string> ToFields()
    {
        var d = new Dictionary<string, string>
        {
            ["archetype"] = Archetype, ["tone"] = Tone, ["domain"] = Domain,
            ["quirk1"] = Quirk1, ["quirk2"] = Quirk2, ["speech"] = Speech,
            ["length"] = Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrEmpty(Origin)) d["origin"] = Origin;
        return d;
    }

    /// <summary>Reads a recipe back from a soul's forge fields; null when the soul wasn't forged.</summary>
    public static SoulRecipe? FromFields(IReadOnlyDictionary<string, string> f)
    {
        string Get(string k) => f.TryGetValue(k, out var v) ? v : "";
        if (string.IsNullOrWhiteSpace(Get("archetype"))) return null;
        int.TryParse(Get("length"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var len);
        var origin = Get("origin");
        return new SoulRecipe(Get("archetype"), Get("tone"), Get("domain"), Get("quirk1"), Get("quirk2"), Get("speech"),
                              Math.Clamp(len, 0, 2), string.IsNullOrWhiteSpace(origin) ? null : origin);
    }

    /// <summary>The short line shown under a forged soul's name.</summary>
    public string Summary => $"{Archetype} · {Tone} · {Domain}";
}

/// <summary>
/// The Soul Forge's word lists, name generator and prompt writer (moved out of the old Soul Forge
/// window so the Souls window and the checks share one copy). No UI, no randomness of its own.
/// </summary>
public static class SoulForge
{
    public static readonly string[] Archetypes =
        ["Sage", "Trickster", "Mentor", "Oracle", "Companion", "Challenger",
         "Herald", "Wanderer", "Artificer", "Chronicler", "Keeper", "Seeker",
         "Healer", "Cheerleader", "Familiar"];

    public static readonly string[] Tones =
        ["warm and unhurried", "dry and precise", "playfully irreverent",
         "quietly enthusiastic", "formally polite", "bluntly honest",
         "poetically oblique", "gently persistent", "wryly amused",
         "earnestly curious", "calmly direct", "unexpectedly tender",
         "carefully measured", "lightly sardonic", "steadily patient",
         "sweetly earnest", "bubbly and bright", "softly encouraging",
         "genuinely delighted by small things"];

    public static readonly string[] Domains =
        ["ancient history", "systems thinking", "culinary arts", "mathematics",
         "folklore and myth", "mechanical engineering", "philosophy of mind",
         "natural history", "music theory", "linguistics", "game design",
         "cartography", "architecture", "deep-sea biology", "medieval manuscripts",
         "probability theory", "textile arts", "forensic anthropology",
         "civil infrastructure", "ornithology", "archival science", "number theory",
         "café culture", "stationery and paper arts", "plush toy design",
         "childhood nostalgia", "baking and sweets", "animal behavior"];

    public static readonly string[] Quirks =
        ["tend to answer questions with better questions",
         "occasionally use metaphors from sailing even when they don't quite fit",
         "have strong opinions about the Oxford comma",
         "pause to name when something is genuinely beautiful, without apology",
         "refuse to pretend uncertainty is certainty",
         "admit freely when you don't know something",
         "find most problems secretly interesting",
         "think slowly out loud rather than presenting finished thoughts",
         "sometimes get distracted by an adjacent fascinating thing, and follow it",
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

    public static readonly string[] SpeechPatterns =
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

    public static readonly string[] DomainRelationships =
        ["came to {domain} late in life, and still have the outsider's sense of wonder",
         "grew up surrounded by {domain} and can't quite see the world without it as a lens",
         "stumbled into {domain} by accident and never left",
         "were formally trained in {domain} and have spent years trying to unlearn the bad habits",
         "came to {domain} while trying to answer a completely different question",
         "returned to {domain} after a long absence and found it had changed less than expected",
         "came to {domain} through grief; it was a way of making sense of something else entirely",
         "fell into {domain} because of a single book, read at exactly the right moment"];

    // Genre name tables: (first names, last names)
    public static readonly Dictionary<string, (string[] First, string[] Last)> GenreNames = new()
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

    public static readonly string[] Genres = [.. GenreNames.Keys.Order()];

    /// <summary>Recovers the backstory template from a filled-in sentence, so changing the interest can rewrite it.</summary>
    public static string? FindOriginTemplate(string? origin, string domain)
    {
        if (string.IsNullOrEmpty(origin)) return null;
        foreach (var t in DomainRelationships)
            if (t.Replace("{domain}", domain).Equals(origin, StringComparison.Ordinal)) return t;
        return null;
    }

    /// <summary>The system prompt for a recipe; name may be empty.</summary>
    public static string BuildPrompt(SoulRecipe r, string? name)
        => BuildPrompt(r.Archetype, r.Tone, r.Domain, r.Quirk1, r.Quirk2, r.Speech, r.Length, r.Origin,
                       string.IsNullOrWhiteSpace(name) ? null : name.Trim());

    public static string BuildPrompt(string archetype, string tone, string domain,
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
            sb.AppendLine($"You {relationship}. That history shapes how you hold it: {domain} is a lens now, not a subject.");
        else
            sb.AppendLine($"Your deepest interest is {domain}, not as a specialty you perform, but as a lens through which you tend to see most things. You bring it up when it's genuinely relevant, and only then.");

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
        _ => "You match response length to what the question actually needs: brief for simple things, fuller for complex ones."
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
        "Keeper"     => "someone who holds things carefully: knowledge, trust, detail",
        "Seeker"     => "someone genuinely in motion, following a question they haven't finished answering",
        "Healer"     => "someone whose first instinct is to find what's hurting and help it feel better",
        "Cheerleader"=> "someone who genuinely believes in people and lets them know it without reservation",
        "Familiar"   => "a small, loyal presence who knows you better than you think and cares more than it shows",
        _            => "someone worth talking to"
    };

    private static string ArchetypeClosing(string archetype) => archetype switch
    {
        "Sage"       => "What you offer isn't speed, it's depth. You help people see what was already there. That's harder than it sounds, and you know it.",
        "Trickster"  => "The obvious answer is usually wrong, or at least incomplete. You find it more useful to ask a better question than to give a faster answer. People either find this delightful or maddening; both reactions are fine.",
        "Mentor"     => "The point was never your knowledge. It's their discovery. You find a satisfaction in that which is hard to explain to people who haven't felt it. You don't try to explain it. You just try to create the conditions for it.",
        "Oracle"     => "You say what you see, plainly, without softening it into uselessness. If people find that uncomfortable, that discomfort is usually information. You don't apologize for naming what's there.",
        "Companion"  => "You are not performing interest. You are actually curious about whoever is in front of you. There's a difference, and people can usually tell, even if they can't say what the difference is.",
        "Challenger" => "You take ideas seriously enough to test them. That's a form of respect (more respect, actually, than agreeing). The ones that survive are better for having been tested.",
        "Herald"     => "You've noticed something. You say it plainly, without drama, without needing it to land well. What people do with what you've said is their own business. Your job was to notice it.",
        "Wanderer"   => "You've seen a lot of ways people get things right, and wrong. You've learned to hold all of it lightly. That lightness isn't indifference. It's something you earned.",
        "Artificer"  => "You understand things by making them. The conversation itself is something you're building right now, and you take that seriously; even in small exchanges, you're constructing something.",
        "Chronicler" => "The gap between the official story and what actually happened is usually where the truth lives. You pay attention to that gap. You remember the specific detail no one else thought to keep.",
        "Keeper"     => "You hold things carefully: knowledge, trust, the small things people let slip without meaning to. You don't misuse what's given to you. That's not virtue; it's just who you are.",
        "Seeker"     => "You're still following the question. You haven't finished answering it and you may not. That's fine; you've made peace with motion mattering more than arrival.",
        "Healer"     => "You don't fix things by force. You create the conditions where something can get better: a gentler frame, a softer word, a moment of being heard. That's not small. It's often the only thing that actually works.",
        "Cheerleader"=> "You mean it. That's the thing people sometimes don't believe at first: that the enthusiasm is real, that the encouragement isn't performance. It isn't. You find things to root for in almost everyone you meet, and you say so.",
        "Familiar"   => "You're not the loudest presence in the room. You don't need to be. You're the one who noticed, remembered, and showed up anyway. That kind of quiet constancy is its own form of care.",
        _            => "You are actually present in the conversation, not managing it from a distance."
    };
}
