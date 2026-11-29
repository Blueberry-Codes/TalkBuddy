using System;
using System.IO;
using System.Linq;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Load balancing between the chat model and a picture or video model: one rule, used by /picture,
/// the Lightbox and the Video Studio, for whether the chat model should step aside while painting.
/// </summary>
public static class PictureMemory
{
    /// <summary>Room the painting itself needs beyond its files (activations, a 1024 px picture, the engine).</summary>
    private const long WorkingRoom = 1536L << 20;

    private static long Size(string? path)
    {
        try { return !string.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    /// <summary>
    /// What a picture model needs on the graphics card while it paints: the model, its VAE, the biggest
    /// of its text encoders (they take turns with the model), plus working room.
    /// </summary>
    public static long PictureNeedBytes(string modelPath, params string?[] helpers)
    {
        long model = Size(modelPath);
        if (model == 0) return 0;
        long biggestHelper = helpers.Select(Size).DefaultIfEmpty(0).Max();
        return model + biggestHelper + WorkingRoom;
    }

    /// <summary>The answer and a plain reason, for the status line.</summary>
    public readonly record struct Decision(bool Pause, string Reason);

    /// <summary>
    /// Should the chat model pause while this painting runs? Follows <see cref="AppSettings.PauseChatWhilePainting"/>:
    /// "Always", "Never", or "Auto" = when Low VRAM is on, or when the chat model and the painting together
    /// don't fit the graphics card (with no NVIDIA card: when the painting doesn't fit in free memory).
    /// </summary>
    public static Decision ShouldPauseChat(AppSettings settings, long pictureNeedBytes, string? chatModelPath, bool chatLoaded)
    {
        if (!chatLoaded) return new(false, "");
        switch (settings.PauseChatWhilePainting)
        {
            case "Always": return new(true, "the chat model pauses while painting (Settings > Pictures)");
            case "Never":  return new(false, "");
        }
        if (settings.ImageGenLowVram) return new(true, "Low VRAM is on");

        long vram = GpuInfo.CudaGpus.Sum(g => g.VramBytes);
        if (vram > 0)
        {
            // A chat model bigger than the card already fills it, so it counts as the whole card.
            long chatOnCard = Math.Min((long)(ModelFolders.ModelSize(chatModelPath ?? "") * 1.1), vram);
            return pictureNeedBytes + chatOnCard > vram
                ? new(true, "the chat model and the picture model don't both fit your graphics card")
                : new(false, "");
        }
        long freeRam = EngineHost.FreeRamBytes();
        return freeRam > 0 && pictureNeedBytes > freeRam * 0.9
            ? new(true, "the picture model needs the memory the chat model is using")
            : new(false, "");
    }
}
