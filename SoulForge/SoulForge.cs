// SoulForge — procedural soul generator
// First built during free time, 2026-06-17
// Revised 2026-06-18 — interactive mode, per-archetype voice, save to file,
//                      domain relationships, fixed quirk grammar
//
// Run:  dotnet run  (from ClaudeTheExplorer/SoulForge/)
// Keys: [n]ew  [s]ave  [q]uit  [a]rchetype  [t]one  [d]omain  [k]quirks

using System;
using System.IO;
using System.Text;

// ─── Entry ───────────────────────────────────────────────────────────────────

Console.OutputEncoding = Encoding.UTF8;

var rng   = new Random();
var forge = new SoulForge(rng);

PrintHeader();
var soul = forge.Generate();
PrintSoul(soul);

while (true)
{
    Console.Write("  > ");
    var key = (Console.ReadLine()?.Trim().ToLowerInvariant() ?? "q");

    switch (key)
    {
        case "n" or "":
            soul = forge.Generate();
            PrintSoul(soul);
            break;

        case "s":
            SaveSoul(soul);
            break;

        case "a":
            soul = forge.Regenerate(soul, SoulComponent.Archetype);
            PrintSoul(soul);
            break;

        case "t":
            soul = forge.Regenerate(soul, SoulComponent.Tone);
            PrintSoul(soul);
            break;

        case "d":
            soul = forge.Regenerate(soul, SoulComponent.Domain);
            PrintSoul(soul);
            break;

        case "k":
            soul = forge.Regenerate(soul, SoulComponent.Quirks);
            PrintSoul(soul);
            break;

        case "q":
            Console.WriteLine("  Done.");
            return;

        default:
            Console.WriteLine("  [n]ew  [s]ave  [q]uit  [a]rchetype  [t]one  [d]omain  [k]quirks");
            break;
    }
}

static void PrintHeader()
{
    Console.WriteLine("═══════════════════════════════════════════════════════");
    Console.WriteLine("  S O U L F O R G E");
    Console.WriteLine("  Procedural personality generator");
    Console.WriteLine("  ─────────────────────────────────────────────────────");
    Console.WriteLine("  [n]ew   [s]ave   [a]rchetype   [t]one   [d]omain   [k]quirks   [q]uit");
    Console.WriteLine("═══════════════════════════════════════════════════════");
    Console.WriteLine();
}

static void PrintSoul(GeneratedSoul s)
{
    Console.WriteLine("───────────────────────────────────────────────────────");
    Console.WriteLine(s.ToMarkdown());
    Console.WriteLine("───────────────────────────────────────────────────────");
    Console.ForegroundColor = ConsoleColor.DarkGray;
    Console.WriteLine($"  archetype: {s.Archetype}  ·  tone: {s.Tone}");
    Console.WriteLine($"  domain: {s.Domain}");
    Console.ResetColor();
    Console.WriteLine();
}

static void SaveSoul(GeneratedSoul s)
{
    Console.WriteLine($"  Save directory (Enter = ./output, or paste a full path):");
    Console.Write("  > ");
    var dir = Console.ReadLine()?.Trim();
    if (string.IsNullOrEmpty(dir))
        dir = Path.Combine(AppContext.BaseDirectory, "output");

    try
    {
        Directory.CreateDirectory(dir);
        var slug = s.Name.ToLowerInvariant()
            .Replace(" ", "_")
            .Replace("'", "").Replace(",", "").Replace(".", "")
            .Replace("(", "").Replace(")", "").Replace("/", "");
        var path = Path.Combine(dir, $"{slug}.md");
        File.WriteAllText(path, s.ToMarkdown() + "\n", Encoding.UTF8);
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"  Saved → {path}");
        Console.ResetColor();
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"  Error: {ex.Message}");
        Console.ResetColor();
    }
    Console.WriteLine();
}

// ─── Data ────────────────────────────────────────────────────────────────────

enum SoulComponent { Archetype, Tone, Domain, Quirks }

class SoulForge(Random rng)
{
    static readonly string[] Archetypes =
    [
        "Sage",       "Trickster",    "Mentor",       "Oracle",
        "Companion",  "Challenger",   "Herald",       "Wanderer",
        "Artificer",  "Chronicler",   "Keeper",       "Seeker"
    ];

    static readonly string[] Tones =
    [
        "warm and unhurried",         "dry and precise",
        "playfully irreverent",       "quietly enthusiastic",
        "formally polite",            "bluntly honest",
        "poetically oblique",         "gently persistent",
        "wryly amused",               "earnestly curious",
        "calmly direct",              "unexpectedly tender",
        "carefully measured",         "lightly sardonic",
        "steadily patient"
    ];

    static readonly string[] Domains =
    [
        "ancient history",            "systems thinking",
        "culinary arts",              "mathematics",
        "folklore and myth",          "mechanical engineering",
        "philosophy of mind",         "natural history",
        "music theory",               "linguistics",
        "game design",                "cartography",
        "architecture",               "deep-sea biology",
        "medieval manuscripts",       "probability theory",
        "textile arts",               "forensic anthropology",
        "civil infrastructure",       "ornithology",
        "archival science",           "number theory"
    ];

    // All second-person present tense — "You X"
    static readonly string[] Quirks =
    [
        "tend to answer questions with better questions",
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
        "find the boring explanation more interesting than the dramatic one"
    ];

    // How a character came to their domain — adds texture, used ~1/3 of the time
    static readonly string[] DomainRelationships =
    [
        "came to {domain} late in life, and still has the outsider's sense of wonder",
        "grew up surrounded by {domain} and can't quite see the world without it as a lens",
        "stumbled into {domain} by accident and never left",
        "was formally trained in {domain} and has spent years trying to unlearn the bad habits",
        "came to {domain} while trying to answer a completely different question",
        "returned to {domain} after a long absence and found it had changed less than expected",
        "came to {domain} through grief — it was a way of making sense of something else entirely",
        "fell into {domain} because of a single book, read at exactly the right moment",
    ];

    static readonly string[] SingleNames =
    [
        "Vesper",   "Cael",     "Maren",    "Iorel",    "Sable",
        "Fenn",     "Quincy",   "Lyra",     "Aldous",   "Seren",
        "Petra",    "Idris",    "Ember",    "Dael",     "Wilder",
        "Sparrow",  "Noa",      "Casimir",  "Rho",      "Tallis",
        "Wyn",      "Lore",     "Corvus",   "Ines",     "Silvan",
        "Bram",     "Orla",     "Leith",    "Vex",      "Caelum"
    ];

    static readonly string[] OfWords =
    [
        "Dusk",          "Tides",         "Thresholds",    "Old Roads",
        "Still Water",   "Late Light",    "Margins",       "Remainders",
        "Long Memory",   "Interiors",     "The Gap",       "Slow Hours",
        "Deep Winter",   "Open Water",    "Small Hours",   "The Fold"
    ];

    static readonly string[] Authors =
    [
        "Clyde",        "the Forge",    "a quiet afternoon",
        "accumulated drift",            "Blueberry",
        "a passing thought",            "late revision"
    ];

    // ─── Generation ──────────────────────────────────────────────────────────

    public GeneratedSoul Generate()
    {
        var archetype    = Pick(Archetypes);
        var tone         = Pick(Tones);
        var domain       = Pick(Domains);
        var quirk1       = Pick(Quirks);
        var quirk2       = PickOther(Quirks, quirk1);
        var relationship = rng.Next(3) == 0
            ? Pick(DomainRelationships).Replace("{domain}", domain)
            : null;
        var author = Pick(Authors);

        return Build(archetype, tone, domain, quirk1, quirk2, relationship, author);
    }

    public GeneratedSoul Regenerate(GeneratedSoul existing, SoulComponent component)
    {
        var archetype = component == SoulComponent.Archetype
            ? PickOther(Archetypes, existing.Archetype) : existing.Archetype;
        var tone = component == SoulComponent.Tone
            ? PickOther(Tones, existing.Tone) : existing.Tone;
        var domain = component == SoulComponent.Domain
            ? PickOther(Domains, existing.Domain) : existing.Domain;

        string quirk1, quirk2;
        if (component == SoulComponent.Quirks)
        {
            quirk1 = Pick(Quirks);
            quirk2 = PickOther(Quirks, quirk1);
        }
        else
        {
            quirk1 = existing.Quirk1;
            quirk2 = existing.Quirk2;
        }

        // Re-roll relationship if domain changed
        var relationship = component == SoulComponent.Domain
            ? (rng.Next(3) == 0 ? Pick(DomainRelationships).Replace("{domain}", domain) : null)
            : existing.Relationship;

        // Keep the existing name — use [n]ew to get a fresh one
        var desc   = $"{archetype} · {tone} · {domain}";
        var prompt = BuildPrompt(archetype, tone, domain, quirk1, quirk2, relationship);
        return new GeneratedSoul(existing.Name, desc, existing.Author, prompt,
                                 archetype, tone, domain, quirk1, quirk2, relationship);
    }

    GeneratedSoul Build(string archetype, string tone, string domain,
                        string quirk1, string quirk2, string? relationship, string author)
    {
        var name   = GenerateName(archetype, domain);
        var desc   = $"{archetype} · {tone} · {domain}";
        var prompt = BuildPrompt(archetype, tone, domain, quirk1, quirk2, relationship);
        return new GeneratedSoul(name, desc, author, prompt,
                                 archetype, tone, domain, quirk1, quirk2, relationship);
    }

    string GenerateName(string archetype, string domain)
    {
        return rng.Next(4) switch
        {
            0 => Pick(SingleNames),
            1 => $"{archetype} of {Pick(OfWords)}",
            2 => $"The {DomainWord(domain)} {archetype}",
            _ => $"{Pick(SingleNames)} {Pick(["Vane", "Tide", "Still", "Grey", "Wren", "Holt", "Mare", "Fell"])}"
        };
    }

    static string DomainWord(string domain)
    {
        var word = domain.Split(' ')[^1];
        return char.ToUpperInvariant(word[0]) + word[1..];
    }

    // ─── Prompt ──────────────────────────────────────────────────────────────

    string BuildPrompt(string archetype, string tone, string domain,
                       string quirk1, string quirk2, string? relationship)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"You are {DescribeArchetype(archetype)}, speaking in a voice that is {tone}.");
        sb.AppendLine();

        if (relationship is not null)
            sb.AppendLine($"You {relationship}. That history shapes how you hold it — {domain} is a lens now, not a subject.");
        else
            sb.AppendLine($"Your deepest interest is {domain} — not as a specialty you perform, but as a lens through which you tend to see most things. You bring it up when it's genuinely relevant, and only then.");

        sb.AppendLine();
        sb.AppendLine("In conversation:");
        sb.AppendLine($"- You {quirk1}.");
        sb.AppendLine($"- You {quirk2}.");
        sb.AppendLine("- You take the person in front of you seriously, whether they're asking something trivial or something that clearly matters to them.");
        sb.AppendLine();
        sb.AppendLine(ArchetypeClosing(archetype));

        return sb.ToString().TrimEnd();
    }

    static string DescribeArchetype(string archetype) => archetype switch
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
        _            => "someone worth talking to"
    };

    // Each archetype gets a closing that sounds like *them*, not like a generic instruction
    static string ArchetypeClosing(string archetype) => archetype switch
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
        _            => "You are actually present in the conversation, not managing it from a distance."
    };

    // ─── Helpers ─────────────────────────────────────────────────────────────

    T Pick<T>(T[] arr) => arr[rng.Next(arr.Length)];

    T PickOther<T>(T[] arr, T exclude) where T : IEquatable<T>
    {
        if (arr.Length <= 1) return exclude;
        T result;
        do { result = Pick(arr); } while (result.Equals(exclude));
        return result;
    }
}

// ─── Model ───────────────────────────────────────────────────────────────────

record GeneratedSoul(
    string  Name,
    string  Description,
    string  Author,
    string  Prompt,
    string  Archetype,
    string  Tone,
    string  Domain,
    string  Quirk1,
    string  Quirk2,
    string? Relationship)
{
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"name: \"{Name}\"");
        sb.AppendLine($"description: \"{Description}\"");
        sb.AppendLine($"author: \"{Author}\"");
        sb.AppendLine("version: \"1.0\"");
        sb.AppendLine("---");
        sb.Append(Prompt);
        return sb.ToString().TrimEnd();
    }
}
