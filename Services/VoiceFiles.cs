using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TalkBuddy.Services;

/// <summary>
/// Where voice files live, and the voices TalkBuddy offers. Two kinds of file:
/// <list type="bullet">
/// <item>Kokoro's speaking model (<c>kokoro-fp16.onnx</c>, 164 MB, or <c>kokoro.onnx</c>). Its voices ship with
/// TalkBuddy (the <c>voices</c> folder KokoroSharp copies next to the exe).</item>
/// <item>Whisper's listening models (<c>ggml-base*.bin</c> 60 to 150 MB, <c>ggml-small*.bin</c> 190 to 490 MB, ...).</item>
/// </list>
/// They come from a <c>voice</c> folder next to TalkBuddy (offline packages) or TalkBuddy's own folder on this PC
/// (<see cref="DefaultFolder"/>, where the online helper puts them). Nothing here downloads anything.
/// </summary>
public static class VoiceFiles
{
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalkBuddy", "Voice");

    /// <summary>Folders searched, in order. Overridable for checks.</summary>
    internal static IReadOnlyList<string>? FoldersOverride { get; set; }

    public static IReadOnlyList<string> Folders => FoldersOverride ??
    [
        Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "voice"),
        DefaultFolder,
    ];

    private static IEnumerable<string> Files(string pattern) => Folders
        .Where(Directory.Exists)
        .SelectMany(d => { try { return Directory.GetFiles(d, pattern); } catch { return []; } });

    /// <summary>Kokoro's model: the half-size one first, never the Chinese-only one.</summary>
    public static string? SpeakingModel() => Files("kokoro*.onnx")
        .Where(f => !Path.GetFileName(f).Contains("-zh", StringComparison.OrdinalIgnoreCase))
        .OrderBy(f => Path.GetFileName(f).Contains("fp16", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .FirstOrDefault();

    /// <summary>Whisper models, quickest first.</summary>
    public static IReadOnlyList<string> ListeningModels() => Files("ggml-*.bin")
        .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
        .OrderBy(SizeRank).ThenBy(f => new FileInfo(f).Length)
        .ToList();

    /// <summary>The listening model named in Settings, else the quickest one.</summary>
    public static string? ListeningModel(string? preferred)
    {
        var all = ListeningModels();
        return all.FirstOrDefault(f => Path.GetFileName(f).Equals(preferred, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault();
    }

    private static int SizeRank(string path)
    {
        var n = Path.GetFileName(path).ToLowerInvariant();
        return n.Contains("tiny") ? 0 : n.Contains("base") ? 1 : n.Contains("small") ? 2 : n.Contains("medium") ? 3 : 4;
    }

    /// <summary>"Quick (base, 60 MB)" and so on, for Settings.</summary>
    public static string ListeningLabel(string path)
    {
        long mb = 0;
        try { mb = new FileInfo(path).Length / 1_000_000; } catch { }
        var kind = SizeRank(path) switch
        {
            0 => "Quickest (tiny)",
            1 => "Quick (base)",
            2 => "Accurate (small)",
            3 => "More accurate (medium)",
            _ => "Most accurate (large)",
        };
        var english = Path.GetFileName(path).Contains(".en", StringComparison.OrdinalIgnoreCase) ? ", English only" : "";
        return $"{kind}{english}, {mb:N0} MB";
    }

    /// <summary>KokoroSharp's voice files (shipped next to TalkBuddy).</summary>
    public static string VoicesFolder => Path.Combine(AppContext.BaseDirectory, "voices");

    public sealed record Voice(string Id, string Name, string Description);

    /// <summary>The English voices TalkBuddy offers, the clearest first (Kokoro's own quality grades).</summary>
    public static IReadOnlyList<Voice> EnglishVoices { get; } =
    [
        new("af_heart", "Heart", "American woman, warm"),
        new("af_bella", "Bella", "American woman, bright"),
        new("af_nicole", "Nicole", "American woman, soft and close"),
        new("bf_emma", "Emma", "British woman, clear"),
        new("af_aoede", "Aoede", "American woman, calm"),
        new("af_kore", "Kore", "American woman, steady"),
        new("af_sarah", "Sarah", "American woman, friendly"),
        new("am_fenrir", "Fenrir", "American man, deep"),
        new("am_michael", "Michael", "American man, easygoing"),
        new("am_puck", "Puck", "American man, lively"),
        new("bm_george", "George", "British man, storyteller"),
        new("bm_fable", "Fable", "British man, gentle"),
        new("bf_isabella", "Isabella", "British woman, warm"),
        new("bf_alice", "Alice", "British woman, crisp"),
        new("bf_lily", "Lily", "British woman, light"),
        new("bm_lewis", "Lewis", "British man, low"),
        new("bm_daniel", "Daniel", "British man, plain"),
        new("af_nova", "Nova", "American woman, young"),
        new("af_sky", "Sky", "American woman, airy"),
        new("af_alloy", "Alloy", "American woman, even"),
        new("af_river", "River", "American woman, relaxed"),
        new("af_jessica", "Jessica", "American woman, chatty"),
        new("am_adam", "Adam", "American man, plain"),
        new("am_echo", "Echo", "American man, light"),
        new("am_eric", "Eric", "American man, brisk"),
        new("am_liam", "Liam", "American man, young"),
        new("am_onyx", "Onyx", "American man, low"),
    ];

    public const string DefaultVoice = "af_heart";

    public static Voice FindVoice(string? id) =>
        EnglishVoices.FirstOrDefault(v => v.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? EnglishVoices[0];
}
