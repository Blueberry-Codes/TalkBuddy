namespace TalkBuddyOnline.Services;

/// <summary>
/// How well a starter model suits this computer: its graphics card, total memory, processor and the free
/// space where models are saved. Plain numbers in, so the checks can try made-up computers (FeatureChecks
/// compiles this file in).
/// </summary>
public static class StarterFit
{
    public enum Rating { Fits, Partly, Processor, Slower, Slow, TooBig, NoRoom }

    /// <summary>Memory Windows and TalkBuddy keep for themselves.</summary>
    public const long SystemReserve = 2_500_000_000;

    /// <summary>Kept free on the drive after a download.</summary>
    public const long DiskMargin = 1_000_000_000;

    /// <param name="sizeGb">The model file, in GB (as Hugging Face counts them).</param>
    /// <param name="vram">The biggest graphics card the engine can use, in bytes; 0 when there is none.</param>
    /// <param name="ram">Total memory in bytes; 0 when unknown.</param>
    /// <param name="threads">Processor threads; 0 when unknown.</param>
    /// <param name="freeDisk">Free bytes where models are saved; -1 when unknown.</param>
    /// <param name="downloaded">Already in the models folder, so it needs no disk space.</param>
    public static Rating Rate(double sizeGb, long vram, long ram, int threads, long freeDisk, bool downloaded)
    {
        long file = (long)(sizeGb * 1e9);
        long need = (long)(file * 1.2);   // the weights plus room for the conversation
        if (!downloaded && freeDisk >= 0 && freeDisk < file + DiskMargin) return Rating.NoRoom;

        // Whatever doesn't fit on the card has to fit in memory beside Windows.
        long usableRam = ram > 0 ? Math.Max(0, ram - SystemReserve) : long.MaxValue / 4;
        if (need > vram + usableRam) return Rating.TooBig;

        if (vram > 0)
            return need <= vram ? Rating.Fits
                 : need <= vram * 1.6 ? Rating.Partly
                 : Rating.Slow;

        // Processor only: the bigger the model, the slower each word, and few threads slow it further.
        double size = threads is > 0 and < 8 ? sizeGb * 1.5 : sizeGb;
        return size <= 3.0 ? Rating.Processor
             : size <= 5.5 ? Rating.Slower
             : Rating.Slow;
    }

    public static string Text(Rating rating, long freeDisk) => rating switch
    {
        Rating.Fits      => "Fits your graphics card",
        Rating.Partly    => "Partly on the processor",
        Rating.Processor => "Runs on the processor",
        Rating.Slower    => "Slower on the processor",
        Rating.Slow      => "Slow on this computer",
        Rating.TooBig    => "Too big for this computer",
        Rating.NoRoom    => $"Not enough disk space ({Size(freeDisk)} free)",
        _                => "",
    };

    /// <summary>Green, amber or red.</summary>
    public static string Color(Rating rating) => rating switch
    {
        Rating.Fits                                       => "#7FC88C",
        Rating.Partly or Rating.Processor or Rating.Slower => "#E8B54A",
        _                                                 => "#E5735F",
    };

    /// <summary>
    /// The model to suggest, as an index, or -1 when none runs: the biggest that fits the graphics card;
    /// otherwise the first in the list that runs at all (the list starts with its gentlest model).
    /// </summary>
    public static int Pick(IReadOnlyList<(double SizeGb, Rating Rating)> models)
    {
        int best = -1;
        for (int i = 0; i < models.Count; i++)
            if (models[i].Rating == Rating.Fits && (best < 0 || models[i].SizeGb > models[best].SizeGb)) best = i;
        if (best >= 0) return best;
        for (int i = 0; i < models.Count; i++)
            if (models[i].Rating is not (Rating.TooBig or Rating.NoRoom)) return i;
        return -1;
    }

    /// <summary>
    /// "This computer: NVIDIA GeForce RTX 5070 (12 GB), 32 GB of memory, 16 processor threads, 209 GB free on D:."
    /// Without a card the engine can use, it says models run on the processor.
    /// </summary>
    public static string Describe(string? gpuName, long vram, long ram, int threads, string? drive, long freeDisk)
    {
        bool card = gpuName is { Length: > 0 } && vram > 0;
        var parts = new List<string>();
        if (card) parts.Add($"{gpuName} ({Size(vram)})");
        if (ram > 0) parts.Add($"{Size(ram)} of memory");
        if (threads > 0) parts.Add($"{threads} processor threads");
        if (drive is { Length: > 0 } && freeDisk >= 0) parts.Add($"{Size(freeDisk)} free on {drive.TrimEnd('\\', '/')}");
        var text = parts.Count > 0 ? "This computer: " + string.Join(", ", parts) + "." : "";
        if (!card) text += (text.Length > 0 ? " " : "") + "No graphics card the engine can use, so models run on the processor.";
        return text;
    }

    /// <summary>Memory and disk the way Windows shows them (1 GB = 1024 MB): "12 GB", "7.5 GB".</summary>
    public static string Size(long bytes)
    {
        double gb = bytes / (1024.0 * 1024 * 1024);
        return gb >= 10 ? $"{gb:F0} GB" : $"{gb:0.#} GB";
    }
}
