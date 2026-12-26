using System.Text;
using Microsoft.Data.Sqlite;

namespace TalkBuddy.Services;

public sealed partial class MemoryStore
{
    /// <summary>Question words that would match almost every note. A fact's own property still matches through <see cref="Mentions"/>.</summary>
    private static readonly HashSet<string> RecallSkip = new(StringComparer.Ordinal)
    {
        "that", "this", "with", "have", "your", "from", "when", "where", "what",
        "which", "who", "whom", "whose", "they", "them", "then", "than", "were",
        "been", "into", "over", "just", "like", "about", "would", "could", "should",
        "there", "their", "here", "some", "want", "tell", "please", "does",
    };

    private bool _searchReady;

    /// <summary>True when every search word is the start of a word in <paramref name="text"/>. An empty search matches.</summary>
    public static bool TextHasAllWords(string? text, string? query)
    {
        var groups = WordGroups(query, 2, skipCommon: false);
        if (groups.Count == 0) return true;
        var tokens = Words(text);
        return groups.All(group => group.Any(word => tokens.Any(token => token.StartsWith(word, StringComparison.Ordinal))));
    }

    /// <summary>Note positions whose text contains the words. An empty search returns every position. Ranked when <paramref name="allWords"/> is false.</summary>
    public IReadOnlyList<int> SearchNotePositions(string? query, bool allWords = true)
    {
        lock (_gate)
        {
            using var db = Open();
            if (!_searchReady) return allWords ? EveryNotePosition(db) : [];
            var match = MatchText(query, allWords);
            if (match is null) return allWords ? EveryNotePosition(db) : [];
            return QueryPositions(db, "notes_fts", match);
        }
    }

    /// <summary>Fact ids whose words contain the search. An empty search returns every id.</summary>
    public IReadOnlyList<long> SearchFactIds(string? query, bool allWords = true)
    {
        lock (_gate)
        {
            using var db = Open();
            if (!_searchReady) return allWords ? EveryFactId(db) : [];
            var match = MatchText(query, allWords);
            if (match is null) return allWords ? EveryFactId(db) : [];
            return QueryIds(db, match);
        }
    }

    private void EnsureSearch(SqliteConnection db)
    {
        Execute(db, """
            CREATE VIRTUAL TABLE IF NOT EXISTS notes_fts USING fts5(
                text,
                tokenize='unicode61');
            """);
        Execute(db, """
            CREATE VIRTUAL TABLE IF NOT EXISTS facts_fts USING fts5(
                subject, property, value, source_line,
                tokenize='unicode61');
            """);
        Execute(db, """
            CREATE TRIGGER IF NOT EXISTS notes_fts_insert AFTER INSERT ON notes BEGIN
                INSERT INTO notes_fts(rowid, text) VALUES (new.position + 1, new.text);
            END;
            """);
        Execute(db, """
            CREATE TRIGGER IF NOT EXISTS notes_fts_delete AFTER DELETE ON notes BEGIN
                DELETE FROM notes_fts WHERE rowid = old.position + 1;
            END;
            """);
        Execute(db, """
            CREATE TRIGGER IF NOT EXISTS notes_fts_update AFTER UPDATE ON notes BEGIN
                DELETE FROM notes_fts WHERE rowid = old.position + 1;
                INSERT INTO notes_fts(rowid, text) VALUES (new.position + 1, new.text);
            END;
            """);
        Execute(db, """
            CREATE TRIGGER IF NOT EXISTS facts_fts_insert AFTER INSERT ON facts BEGIN
                INSERT INTO facts_fts(rowid, subject, property, value, source_line)
                VALUES (new.id, new.subject, new.property, new.value, new.source_line);
            END;
            """);
        Execute(db, """
            CREATE TRIGGER IF NOT EXISTS facts_fts_delete AFTER DELETE ON facts BEGIN
                DELETE FROM facts_fts WHERE rowid = old.id;
            END;
            """);
        Execute(db, """
            CREATE TRIGGER IF NOT EXISTS facts_fts_update AFTER UPDATE ON facts BEGIN
                DELETE FROM facts_fts WHERE rowid = old.id;
                INSERT INTO facts_fts(rowid, subject, property, value, source_line)
                VALUES (new.id, new.subject, new.property, new.value, new.source_line);
            END;
            """);
        Execute(db, "DELETE FROM notes_fts;");
        Execute(db, "DELETE FROM facts_fts;");
        Execute(db, "INSERT INTO notes_fts(rowid, text) SELECT position + 1, text FROM notes;");
        Execute(db, "INSERT INTO facts_fts(rowid, subject, property, value, source_line) SELECT id, subject, property, value, source_line FROM facts;");
        _searchReady = true;
    }

    private string? MatchText(string? query, bool allWords)
    {
        var groups = WordGroups(query, allWords ? 2 : 4, skipCommon: !allWords);
        if (groups.Count == 0) return null;
        var parts = groups.Select(group => group.Count == 1
            ? Quoted(group[0])
            : "(" + string.Join(" OR ", group.Select(Quoted)) + ")");
        return string.Join(allWords ? " AND " : " OR ", parts);
    }

    private static string Quoted(string word) => word + "*";

    private static List<int> QueryPositions(SqliteConnection db, string table, string match)
    {
        try
        {
            using var cmd = db.CreateCommand();
            var safe = match.Replace("'", "''");
            cmd.CommandText = $"SELECT rowid FROM {table} WHERE {table} MATCH '{safe}' ORDER BY bm25({table}), rowid;";
            using var rows = cmd.ExecuteReader();
            var found = new List<int>();
            while (rows.Read()) found.Add(Convert.ToInt32(rows.GetInt64(0)) - 1);
            return found;
        }
        catch (SqliteException)
        {
            return [];
        }
    }

    private static List<long> QueryIds(SqliteConnection db, string match)
    {
        try
        {
            using var cmd = db.CreateCommand();
            var safe = match.Replace("'", "''");
            cmd.CommandText = $"SELECT rowid FROM facts_fts WHERE facts_fts MATCH '{safe}' ORDER BY bm25(facts_fts), rowid;";
            using var rows = cmd.ExecuteReader();
            var found = new List<long>();
            while (rows.Read()) found.Add(rows.GetInt64(0));
            return found;
        }
        catch (SqliteException)
        {
            return [];
        }
    }

    private static List<int> EveryNotePosition(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT position FROM notes ORDER BY position;";
        using var rows = cmd.ExecuteReader();
        var found = new List<int>();
        while (rows.Read()) found.Add(rows.GetInt32(0));
        return found;
    }

    private static List<long> EveryFactId(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id FROM facts ORDER BY id;";
        using var rows = cmd.ExecuteReader();
        var found = new List<long>();
        while (rows.Read()) found.Add(rows.GetInt64(0));
        return found;
    }

    /// <summary>Words of a search. favourite and favorite stay a pair. Other spellings stay as written.</summary>
    private static List<List<string>> WordGroups(string? query, int minLength, bool skipCommon)
    {
        var groups = new List<List<string>>();
        var current = new StringBuilder();
        var text = (query ?? "").Replace('\u2019', '\'').Replace('\u2018', '\'');
        if (text.ToLowerInvariant().Length != text.Length) return groups;
        text = text.ToLowerInvariant();
        void Flush()
        {
            var word = current.ToString().Trim('\'');
            current.Clear();
            if (word.Length < minLength || groups.Count >= 12) return;
            if (skipCommon && RecallSkip.Contains(word)) return;
            var alias = word switch
            {
                "favorite" or "favorites" => "favourite",
                "favourite" or "favourites" => "favorite",
                _ => (string?)null,
            };
            groups.Add(alias is null ? [word] : [word, alias]);
        }
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c)) current.Append(c);
            else Flush();
        }
        Flush();
        return groups;
    }

    private static List<string> Words(string? text)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        var lowered = (text ?? "").Replace('\u2019', '\'').Replace('\u2018', '\'');
        if (lowered.ToLowerInvariant().Length != lowered.Length) return words;
        lowered = lowered.ToLowerInvariant();
        void Flush()
        {
            var word = current.ToString().Trim('\'');
            current.Clear();
            if (word.Length > 0) words.Add(word);
        }
        foreach (var c in lowered)
        {
            if (char.IsLetterOrDigit(c)) current.Append(c);
            else Flush();
        }
        Flush();
        return words;
    }
}
