using SkiaSharp;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Pictures the person shows the chat model. Each one is copied (made smaller) into TalkBuddy's own folder when it's
/// added, so the conversation keeps it even if the original moves, and the copy goes when the conversation is deleted.
/// Only the newest few are shown to the model each turn: a picture costs hundreds of tokens and a moment to look at.
/// No UI.
/// </summary>
public static class ChatPictures
{
    /// <summary>How many pictures one message can carry.</summary>
    public const int MaxPerMessage = 4;

    /// <summary>How many of a conversation's pictures the model is shown each turn (the newest); older ones become a short note.</summary>
    public const int MaxShown = 4;

    /// <summary>The longest side a copy keeps. Vision files read pictures at about 768 pixels, so this loses nothing.</summary>
    public const int LongSide = 1536;

    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"];

    /// <summary>Where the copies live (checks point it somewhere else).</summary>
    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "ChatPictures");

    public static bool IsPicture(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Copies a picture file into the folder, made smaller when it's large. Throws InvalidDataException when it can't be read.</summary>
    public static string Import(string sourcePath)
    {
        using var data = SKData.Create(sourcePath) ?? throw new InvalidDataException("The file couldn't be opened.");
        return Import(data);
    }

    /// <summary>Copies a picture (a file's bytes, or a pasted picture encoded as PNG) into the folder.</summary>
    public static string Import(SKData data)
    {
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("It isn't a picture TalkBuddy can read.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var full = new SKBitmap(info);
        var result = codec.GetPixels(info, full.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new InvalidDataException("It isn't a picture TalkBuddy can read.");

        double scale = Math.Min(1.0, LongSide / (double)Math.Max(info.Width, info.Height));
        using var small = scale < 1.0
            ? full.Resize(new SKImageInfo(Math.Max(1, (int)(info.Width * scale)), Math.Max(1, (int)(info.Height * scale))), new SKSamplingOptions(SKCubicResampler.Mitchell))
            : null;
        var picture = small ?? full;

        // Photos keep well as JPEG; pictures with see-through parts (screenshots of icons, drawings) stay PNG
        bool seeThrough = codec.Info.AlphaType != SKAlphaType.Opaque && HasSeeThroughPixels(picture);
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, Guid.NewGuid().ToString("N") + (seeThrough ? ".png" : ".jpg"));
        using var image = SKImage.FromBitmap(picture);
        using var encoded = image.Encode(seeThrough ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 90);
        using (var file = File.Create(path)) encoded.SaveTo(file);
        return path;
    }

    private static bool HasSeeThroughPixels(SKBitmap bitmap)
    {
        // A sample is enough: a few hundred evenly spread pixels
        int stepX = Math.Max(1, bitmap.Width / 24), stepY = Math.Max(1, bitmap.Height / 24);
        for (int y = 0; y < bitmap.Height; y += stepY)
            for (int x = 0; x < bitmap.Width; x += stepX)
                if (bitmap.GetPixel(x, y).Alpha < 250) return true;
        return false;
    }

    /// <summary>The picture as a data URL for a chat request ("data:image/jpeg;base64,...").</summary>
    public static string DataUrl(string path) => $"data:{MediaType(path)};base64,{Convert.ToBase64String(File.ReadAllBytes(path))}";

    public static string MediaType(string path) =>
        Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";

    /// <summary>True for a copy TalkBuddy made (only those are ever deleted).</summary>
    public static bool IsOurs(string path)
    {
        try
        {
            var folder = Path.GetFullPath(Folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Deletes TalkBuddy's own copies among <paramref name="paths"/>; anything else is left alone.</summary>
    public static void Delete(IEnumerable<string>? paths)
    {
        foreach (var path in paths ?? [])
            try { if (IsOurs(path) && File.Exists(path)) File.Delete(path); }
            catch { }
    }

    /// <summary>The note that stands in for pictures the model isn't shown.</summary>
    public static string Note(int count, bool canSee) =>
        (count == 1 ? "[The person shared a picture here" : $"[The person shared {count} pictures here")
        + (canSee ? ", shown earlier in the conversation.]" : ", which you can't see.]");

    /// <summary>
    /// The history the model gets: the newest <see cref="MaxShown"/> pictures stay pictures, older ones (or all, when
    /// the model can't see) become a short note in the text. Missing files are left out quietly.
    /// </summary>
    public static List<ConversationMessage> ForModel(IReadOnlyList<ConversationMessage> history, bool canSee)
    {
        var result = new List<ConversationMessage>(history.Count);
        int budget = canSee ? MaxShown : 0;
        // Walk from the newest, so the newest pictures are the ones kept
        for (int i = history.Count - 1; i >= 0; i--)
        {
            var message = history[i];
            if (message.Pictures is not { Count: > 0 } pictures) { result.Add(message); continue; }
            var existing = pictures.Where(File.Exists).ToList();
            var kept = existing.TakeLast(Math.Min(budget, existing.Count)).ToList();
            budget -= kept.Count;
            int dropped = existing.Count - kept.Count, gone = pictures.Count - existing.Count;
            var content = message.Content;
            if (dropped > 0) content = (content + "\n\n" + Note(dropped, canSee)).Trim();
            if (gone > 0) content = (content + "\n\n" + (gone == 1 ? "[A picture was shared here, but its file is no longer on this computer.]"
                                                                     : $"[{gone} pictures were shared here, but their files are no longer on this computer.]")).Trim();
            result.Add(message with { Content = content, Pictures = kept.Count > 0 ? kept : null });
        }
        result.Reverse();
        return result;
    }

    /// <summary>True when any message in <paramref name="history"/> carries a picture.</summary>
    public static bool Any(IReadOnlyList<ConversationMessage> history) => history.Any(m => m.Pictures is { Count: > 0 });
}
