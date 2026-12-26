using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;

namespace TalkBuddy.Services;

/// <summary>Shared persistence for the memory window and save_note/read_notes tools.</summary>
public sealed class NotesStore
{
    public const int MaxNotesChars = 8_000;
    public const int MaxAgentNoteChars = 500;

    // All instances in the app share this lock, including the tool executor and UI.
    private static readonly object Gate = new();
    private static readonly Regex Lines = new(@"[^\r\n]+", RegexOptions.Compiled);
    private static readonly Regex DatedNote = new(
        @"^- \[(?<date>\d{4}-\d{2}-\d{2})\] (?<text>.*)$", RegexOptions.Compiled);
    private readonly string _path;
    private readonly string _mutexName;

    public sealed record Entry(int Offset, int Length, string Prefix, string Text, string DateLabel);
    public sealed record Snapshot(string Content, IReadOnlyList<Entry> Entries);
    public sealed class ChangedException() : InvalidOperationException(
        "Your saved notes changed while this window was open. Reload notes to see the latest version. Your draft will be kept.");

    /// <summary>Fires after a note is saved, edited, or deleted. Listeners run outside the file lock.</summary>
    public event Action? Changed;

    public NotesStore(string? path = null)
    {
        _path = Path.GetFullPath(path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TalkBuddy", "Notes.md"));
        var identity = OperatingSystem.IsWindows() ? _path.ToUpperInvariant() : _path;
        _mutexName = "TalkBuddy.Notes." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    public Snapshot Load()
    {
        return WithLock(() => Parse(ReadContent()));
    }

    public string ReadForModel()
    {
        var content = Load().Content.Trim();
        return content.Length == 0 ? "No notes saved yet." : content;
    }

    public Snapshot Add(string note)
    {
        note = NormalizeNote(note);
        var snapshot = WithLock(() =>
        {
            var existing = ReadContent();
            var separator = existing.Length > 0 && !existing.EndsWith('\n') && !existing.EndsWith('\r')
                ? Environment.NewLine : "";
            var content = existing + separator + $"- [{DateTime.Now:yyyy-MM-dd}] {note}{Environment.NewLine}";
            ValidateSize(content, existing);
            WriteContent(content);
            return Parse(content);
        });
        Changed?.Invoke();
        return snapshot;
    }

    public Snapshot Update(Snapshot snapshot, Entry entry, string note)
    {
        note = NormalizeNote(note);
        RequireEntry(snapshot, entry);
        var content = snapshot.Content.Remove(entry.Offset, entry.Length)
            .Insert(entry.Offset, entry.Prefix + note);
        var saved = SaveChanges(snapshot, content);
        Changed?.Invoke();
        return saved;
    }

    public Snapshot Delete(Snapshot snapshot, Entry entry)
    {
        RequireEntry(snapshot, entry);
        var length = entry.Length;
        var end = entry.Offset + length;
        if (end < snapshot.Content.Length && snapshot.Content[end] == '\r') { length++; end++; }
        if (end < snapshot.Content.Length && snapshot.Content[end] == '\n') length++;
        var saved = SaveChanges(snapshot, snapshot.Content.Remove(entry.Offset, length));
        Changed?.Invoke();
        return saved;
    }

    public static string NormalizeNote(string note)
    {
        note = NormalizeText(note);
        if (note.Length == 0) throw new ArgumentException("Write something to remember first.");
        return note;
    }

    /// <summary>Available note text, allowing for the dated prefix and the rest of memory.</summary>
    public static int AvailableCharacters(Snapshot snapshot, Entry? entry = null)
    {
        if (entry is not null)
        {
            RequireEntry(snapshot, entry);
            return Math.Max(0, MaxNotesChars - (snapshot.Content.Length - entry.Length + entry.Prefix.Length));
        }
        int separator = snapshot.Content.Length > 0 && !snapshot.Content.EndsWith('\n') && !snapshot.Content.EndsWith('\r')
            ? Environment.NewLine.Length : 0;
        int overhead = $"- [{DateTime.Now:yyyy-MM-dd}] ".Length + Environment.NewLine.Length + separator;
        return Math.Max(0, MaxNotesChars - snapshot.Content.Length - overhead);
    }

    public static string NormalizeText(string text) =>
        text.Trim().Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', ' ');

    private Snapshot SaveChanges(Snapshot snapshot, string content)
    {
        return WithLock(() =>
        {
            if (!string.Equals(ReadContent(), snapshot.Content, StringComparison.Ordinal))
                throw new ChangedException();
            ValidateSize(content, snapshot.Content);
            WriteContent(content);
            return Parse(content);
        });
    }

    private static void RequireEntry(Snapshot snapshot, Entry entry)
    {
        if (!snapshot.Entries.Contains(entry))
            throw new ArgumentException("Select a saved note first.");
    }

    private static void ValidateSize(string content, string previous)
    {
        // Existing hand-edited files may already exceed the cap. Let users shorten them.
        if (content.Length > MaxNotesChars && content.Length >= previous.Length)
            throw new InvalidOperationException(
                "This note would exceed the 8,000-character memory limit. Shorten it, or open Memory to delete or shorten another note.");
    }

    private T WithLock<T>(Func<T> action)
    {
        lock (Gate)
        {
            // A second app process shares Notes.md too. Serialize the entire read/modify/write.
            using var mutex = new Mutex(false, _mutexName);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                    throw new IOException("Saved notes are busy in another TalkBuddy window. Try again.");
            }
            catch (AbandonedMutexException) { /* The owning process exited; this thread now owns the mutex. */ }
            try { return action(); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private string ReadContent()
    {
        try { return File.ReadAllText(_path); }
        catch (FileNotFoundException) { return ""; }
        catch (DirectoryNotFoundException) { return ""; }
    }

    private void WriteContent(string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(_path))!;
        Directory.CreateDirectory(directory);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, _path, overwrite: true);
    }

    private static Snapshot Parse(string content)
    {
        var entries = new List<Entry>();
        foreach (Match line in Lines.Matches(content))
        {
            if (string.IsNullOrWhiteSpace(line.Value)) continue;
            var dated = DatedNote.Match(line.Value);
            entries.Add(dated.Success
                ? new Entry(line.Index, line.Length, line.Value[..dated.Groups["text"].Index],
                    dated.Groups["text"].Value, dated.Groups["date"].Value)
                : new Entry(line.Index, line.Length, "", line.Value, "Saved note"));
        }
        return new Snapshot(content, entries.AsReadOnly());
    }
}
