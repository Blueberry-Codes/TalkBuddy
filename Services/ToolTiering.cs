using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Resolves which tool tier a model should see. Small local models pick tools less
/// reliably as the list grows, so smaller models get a smaller menu unless the user
/// overrides it. See AppSettings.ToolSetMode ("Auto" / "Basic" / "Standard" / "Full").
/// </summary>
public static class ToolTiering
{
    /// <summary>
    /// Told to the model whenever tools are offered. Without it, capable models sometimes turn
    /// "tell me a story" into creating folders and files (seen with Qwen3-30B, 2026-11-25).
    /// </summary>
    public const string Etiquette =
        "About your tools: they work with files in the person's workspace folder. Only use a tool when the person asks you to save, " +
        "open, read, list, change, move or delete files, or when a question really needs one (today's date, a calculation, a document " +
        "they mention). For everything else (stories, answers, advice, conversation), reply directly in the chat without tools. " +
        "If the person declines a tool, don't ask again for this request; answer in the chat instead.";

    /// <summary>What a runner tells the model when the person presses "Don't allow".</summary>
    public const string DeclinedResult =
        "The person chose not to allow this. Don't try this or a similar tool again for this request; reply in the chat instead.";

    private const long BasicMaxBytes    = 5_000_000_000L;  // < 5 GB  → Tier 1 only
    private const long StandardMaxBytes = 15_000_000_000L; // < 15 GB → Tier 1+2; >= 15 GB → Tier 1+2+3

    public const int Basic    = 1;
    public const int Standard = 2;
    public const int Full     = 3;

    // Sentinel returned when the user has turned tiering off entirely (AppSettings.ToolTieringEnabled
    // = false) — every tool is <= this, including any tier added above Full in the future.
    public const int Unlimited = int.MaxValue;

    /// <summary>Resolves the max tool tier for the given settings and active model.</summary>
    public static int ResolveMaxTier(AppSettings settings, ModelInfo? activeModel)
    {
        if (!settings.ToolTieringEnabled) return Unlimited;
        return settings.ToolSetMode switch
        {
            "Basic"    => Basic,
            "Standard" => Standard,
            "Full"     => Full,
            _          => AutoTierForModel(activeModel), // "Auto" or unrecognised value
        };
    }

    /// <summary>True if the named tool is allowed at the given tier ceiling (unknown tool names
    /// pass through — ToolExecutor's own switch reports "Unknown tool" for those).</summary>
    public static bool IsAllowed(string toolName, int maxTier)
    {
        var tool = ToolExecutor.AllTools.FirstOrDefault(t => t.Name == toolName);
        return tool is null || tool.Tier <= maxTier;
    }

    public static string TierLabel(int tier) => tier switch
    {
        Basic    => "Basic",
        Standard => "Standard",
        _        => "Full", // Full and Unlimited both read as "Full" to the user
    };

    /// <summary>Plain-English explanation shown in chat (as a pill) and sent back to the model
    /// as the tool result, so both the model and the user understand why nothing happened.</summary>
    public static string BlockedMessage(string toolName, int maxTier) =>
        $"The \"{toolName}\" tool isn't turned on right now — only {TierLabel(maxTier)} tools are " +
        "available for this model. To allow more, open Settings → Agent Tools → Tool Set.";

    private static int AutoTierForModel(ModelInfo? model)
    {
        var bytes = model?.SizeBytes ?? 0;
        // Unknown size (e.g. a remote llama.cpp server that didn't report one) — assume
        // Standard rather than either extreme; safer than guessing Full, more useful than Basic.
        if (bytes <= 0) return Standard;
        if (bytes < BasicMaxBytes) return Basic;
        if (bytes < StandardMaxBytes) return Standard;
        return Full;
    }

    public static IEnumerable<ToolDefinition> ToolsForTier(int maxTier) =>
        ToolExecutor.AllTools.Where(t => t.Tier <= maxTier);
}
