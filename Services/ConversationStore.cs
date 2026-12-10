using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

public class ConversationStore
{
    private static readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
        Converters    = { new JsonStringEnumConverter() }
    };

    private readonly string _dir;

    public ConversationStore(string? directory = null)
    {
        _dir = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TalkBuddy", "Conversations");
        Directory.CreateDirectory(_dir);
    }

    /// <summary>Sends a file to the Recycle Bin. The checks swap in a plain delete (never the real Recycle Bin).</summary>
    internal Func<string, bool> SendToRecycleBin { get; set; } = RecycleBin.TryDelete;

    public List<ConversationRecord> LoadAll()
    {
        var records = new List<ConversationRecord>();
        foreach (var file in Directory.EnumerateFiles(_dir, "*.json").ToList())
        {
            try
            {
                var record = JsonSerializer.Deserialize<ConversationRecord>(
                    File.ReadAllText(file), _json);
                if (record is null) continue;
                // A chat brought back from the Recycle Bin still has the name it was deleted under
                // ("TalkBuddy chat (Trip plans).json"): it takes its own name back, so opening and saving it work.
                var own = Path.Combine(_dir, $"{record.Id}.json");
                if (!string.Equals(Path.GetFileName(file), Path.GetFileName(own), StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsPlainId(record.Id) || File.Exists(own)) continue;   // never two copies of one chat
                    File.Move(file, own);
                }
                records.Add(record);
            }
            catch { /* skip corrupted files */ }
        }
        return [.. records.OrderByDescending(r => r.UpdatedAt)];
    }

    private static bool IsPlainId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !id.Contains("..");

    /// <summary>
    /// One conversation by id, reading only its own file (opening a chat used to read them all).
    /// Null when it doesn't exist, can't be read, or the id isn't a plain file name.
    /// </summary>
    public ConversationRecord? Load(string id)
    {
        if (!IsPlainId(id)) return null;
        var path = Path.Combine(_dir, $"{id}.json");
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ConversationRecord>(File.ReadAllText(path), _json) : null;
        }
        catch { return null; }   // same as LoadAll: a damaged file is skipped, not fatal
    }

    public void Save(ConversationRecord record)
    {
        record.UpdatedAt = DateTime.UtcNow;
        var path = Path.Combine(_dir, $"{record.Id}.json");
        var tmp  = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(record, _json));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Removes a conversation for good: only for an empty one the person never sees (autosave tidying up).</summary>
    public void Delete(string id)
    {
        var path = Path.Combine(_dir, $"{id}.json");
        if (!File.Exists(path)) return;
        var (_, pictures) = ReadForDelete(path);
        File.Delete(path);
        ChatPictures.Delete(pictures);
    }

    /// <summary>
    /// The person deleted a conversation: it goes to the Recycle Bin under a name they'll recognise there
    /// ("TalkBuddy chat (Trip plans).json"), and the pictures they shared in it go too, so restoring brings it
    /// all back (<see cref="LoadAll"/> gives a restored chat its own name back). Throws when Windows won't take
    /// it; the conversation is then left as it was.
    /// </summary>
    public void MoveToRecycleBin(string id)
    {
        if (!IsPlainId(id)) return;
        var path = Path.Combine(_dir, $"{id}.json");
        if (!File.Exists(path)) return;
        var (title, pictures) = ReadForDelete(path);
        var named = Path.Combine(_dir, RecycleName(title));
        for (int n = 2; File.Exists(named); n++) named = Path.Combine(_dir, RecycleName(title, n));
        File.Move(path, named);
        bool recycled;
        try { recycled = SendToRecycleBin(named); }
        catch { recycled = false; }
        if (!recycled && File.Exists(named))
        {
            try { File.Move(named, path); } catch { }
            throw new IOException("Windows didn't take it into the Recycle Bin");
        }
        foreach (var picture in pictures)
            try { if (ChatPictures.IsOurs(picture) && File.Exists(picture)) SendToRecycleBin(picture); } catch { }
    }

    /// <summary>"TalkBuddy chat (Trip plans).json": what the Recycle Bin shows for a deleted conversation.</summary>
    internal static string RecycleName(string? title, int n = 1)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string((title ?? "").Select(c => Array.IndexOf(invalid, c) >= 0 || char.IsControl(c) ? ' ' : c).ToArray());
        clean = Regex.Replace(clean, @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (clean.Length > 60)
        {
            int cut = char.IsHighSurrogate(clean[59]) ? 59 : 60;   // never half an emoji
            clean = clean[..cut].TrimEnd('.', ' ');
        }
        var name = clean.Length == 0 ? "TalkBuddy chat" : $"TalkBuddy chat ({clean})";
        return (n > 1 ? $"{name} {n}" : name) + ".json";
    }

    /// <summary>A conversation's title and the pictures shown in it (TalkBuddy's own copies, which go with it).</summary>
    private static (string? Title, List<string> Pictures) ReadForDelete(string path)
    {
        try
        {
            var record = JsonSerializer.Deserialize<ConversationRecord>(File.ReadAllText(path), _json);
            return (record?.Title, record?.Messages.SelectMany(m => m.Pictures ?? []).ToList() ?? []);
        }
        catch { return (null, []); }
    }
}
