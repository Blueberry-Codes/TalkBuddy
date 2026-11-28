using System.IO;
using System.Text.Json;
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

    public List<ConversationRecord> LoadAll()
    {
        var records = new List<ConversationRecord>();
        foreach (var file in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<ConversationRecord>(
                    File.ReadAllText(file), _json);
                if (record is not null) records.Add(record);
            }
            catch { /* skip corrupted files */ }
        }
        return [.. records.OrderByDescending(r => r.UpdatedAt)];
    }

    /// <summary>
    /// One conversation by id, reading only its own file (opening a chat used to read them all).
    /// Null when it doesn't exist, can't be read, or the id isn't a plain file name.
    /// </summary>
    public ConversationRecord? Load(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".."))
            return null;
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

    public void Delete(string id)
    {
        var path = Path.Combine(_dir, $"{id}.json");
        if (!File.Exists(path)) return;
        // The pictures shown in it are TalkBuddy's own copies: they go with it
        List<string> pictures = [];
        try
        {
            var record = JsonSerializer.Deserialize<ConversationRecord>(File.ReadAllText(path), _json);
            pictures = record?.Messages.SelectMany(m => m.Pictures ?? []).ToList() ?? [];
        }
        catch { }
        File.Delete(path);
        ChatPictures.Delete(pictures);
    }
}
