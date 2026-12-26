using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TalkBuddy.Services;

public sealed partial class MemoryStore
{
    /// <summary>One saved fact. <see cref="ReplacedBy"/> set, or <see cref="Past"/>, means it is an earlier value.</summary>
    public sealed record Fact(
        long Id, string Subject, string Property, string Value, string Source,
        string Soul, bool Past, bool Pinned, string Created, long? ReplacedBy)
    {
        public bool IsCurrent => !Past && ReplacedBy is null;
        public string Label
        {
            get
            {
                var earlier = IsCurrent ? "" : "used to · ";
                var pin = Pinned && IsCurrent ? "pinned · " : "";
                var who = string.IsNullOrEmpty(Soul) ? "" : $" · {Soul}";
                return $"{earlier}{pin}{Subject}, {Property}: {Value}{who}";
            }
        }
    }

    public readonly record struct Remembered(Fact Fact, bool KeptPrevious);

    public static string Clean(string text) =>
        string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Identity of a property. favourite and favorite match. lives and live match. from stays from.</summary>
    public static string PropertyKey(string property) =>
        string.Join(' ', Clean(property).ToLowerInvariant().Split(' ').Select(AliasStem));

    public static string SubjectKey(string subject) => Clean(subject).ToLowerInvariant();

    /// <summary>True when the message uses a word from the property. Short words such as "in" do not count.</summary>
    public static bool Mentions(string property, string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        var text = AliasWords(message.ToLowerInvariant());
        foreach (var word in PropertyKey(property).Split(' '))
        {
            if (word.Length < 4) continue;
            if (HasWord(text, word)) return true;
        }
        return false;
    }

    /// <summary>True when the message is asking about an earlier value.</summary>
    public static bool AsksPast(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        var text = message.ToLowerInvariant();
        return text.Contains("used to") || text.Contains("use to") || text.Contains("previously")
            || text.Contains("before that") || text.Contains("what did") || text.Contains("where did")
            || text.Contains("who did") || text.Contains("used to be");
    }

    /// <summary>
    /// Saves a fact in the words given. The same subject and property replaces the current value and keeps the old one.
    /// A past value is stored behind the current one and does not become the current value.
    /// </summary>
    public Remembered Remember(string subject, string property, string value, string? source,
        string? soul, bool past, bool pinned)
    {
        subject = Clean(subject);
        property = Clean(property);
        value = Clean(value);
        source = Clean(source ?? "");
        soul = Clean(soul ?? "");
        if (subject.Length == 0) throw new ArgumentException("Write who this fact is about.");
        if (property.Length == 0) throw new ArgumentException("Write what kind of fact this is.");
        if (value.Length == 0) throw new ArgumentException("Write the fact itself.");
        subject = Cut(subject, 80);
        property = Cut(property, 80);
        value = Cut(value, 500);
        source = Cut(source, 500);
        if (source.Length == 0) source = Cut($"{subject}, {property}: {value}", 500);
        var keepPin = pinned && !past;

        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            var all = ReadFacts(db, tx);
            var current = all.FirstOrDefault(f => f.IsCurrent && SameKey(f, subject, property, soul));
            var sameValue = current is not null && string.Equals(current.Value, value, StringComparison.Ordinal);

            if (current is not null && sameValue && past == current.Past)
            {
                UpdateFlags(db, tx, current.Id, keepPin, source);
                tx.Commit();
                return new Remembered(current with { Pinned = keepPin, Source = source }, false);
            }
            if (current is not null && sameValue && past && !current.Past)
            {
                SetPast(db, tx, current.Id, source);
                tx.Commit();
                return new Remembered(current with { Past = true, Pinned = false, Source = source }, false);
            }
            if (past)
            {
                var earlier = all.FirstOrDefault(f => !f.IsCurrent && SameKey(f, subject, property, soul)
                    && string.Equals(f.Value, value, StringComparison.Ordinal));
                if (earlier is not null)
                {
                    UpdateFlags(db, tx, earlier.Id, false, source);
                    tx.Commit();
                    return new Remembered(earlier with { Pinned = false, Source = source }, false);
                }
            }

            var created = Now();
            long? behind = past ? current?.Id : null;
            long id = InsertFact(db, tx, subject, property, value, source, soul, past, keepPin, behind, created);
            var kept = false;
            if (!past && current is not null)
            {
                Supersede(db, tx, current.Id, id);
                kept = true;
            }
            tx.Commit();
            return new Remembered(new Fact(id, subject, property, value, source, soul, past, keepPin, created, behind), kept);
        }
    }

    private static bool SameKey(Fact fact, string subject, string property, string soul) =>
        SubjectKey(fact.Subject) == SubjectKey(subject)
        && PropertyKey(fact.Property) == PropertyKey(property)
        && string.Equals(fact.Soul, soul, StringComparison.Ordinal);

    public IReadOnlyList<Fact> ListFacts()
    {
        lock (_gate)
        {
            using var db = Open();
            return ReadFacts(db, null);
        }
    }

    /// <summary>Removes one value. The value it had replaced becomes current again.</summary>
    public void Forget(long id)
    {
        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using (var update = db.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = """
                    UPDATE facts
                    SET replaced_by = (SELECT replaced_by FROM facts WHERE id = $id)
                    WHERE replaced_by = $id;
                    """;
                update.Parameters.AddWithValue("$id", id);
                update.ExecuteNonQuery();
            }
            using (var delete = db.CreateCommand())
            {
                delete.Transaction = tx;
                delete.CommandText = "DELETE FROM facts WHERE id = $id;";
                delete.Parameters.AddWithValue("$id", id);
                delete.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Removes every fact. Notes stay, and suggestions that have not been accepted stay.</summary>
    public void ForgetAllFacts()
    {
        lock (_gate)
        {
            using var db = Open();
            Execute(db, "DELETE FROM facts;");
        }
    }

    /// <summary>Pinned facts for the system prompt. A soul-only fact appears only while that soul is active.</summary>
    public string PinnedBlock(string? soul)
    {
        var rows = ListFacts().Where(f => f.IsCurrent && f.Pinned && VisibleTo(f, soul)).OrderBy(f => f.Id).ToList();
        if (rows.Count == 0) return "";
        return PinnedHeader + "\n" + string.Join("\n", rows.Select(Line));
    }

    private string FactBlock(int budgetChars, string? message, string? soul)
    {
        var rows = ListFacts();
        bool past = AsksPast(message);
        var chosen = new List<Fact>();
        foreach (var fact in rows.Where(f => f.IsCurrent && !f.Pinned && VisibleTo(f, soul) && Mentions(f.Property, message)).OrderBy(f => f.Id))
            chosen.Add(fact);
        var found = new HashSet<long>(SearchFactIds(message, allWords: false));
        foreach (var fact in rows.Where(f => found.Contains(f.Id) && f.IsCurrent && !f.Pinned && VisibleTo(f, soul) && !chosen.Contains(f)).OrderBy(f => f.Id))
            chosen.Add(fact);
        foreach (var fact in rows.Where(f => f.IsCurrent && !f.Pinned && VisibleTo(f, soul) && !chosen.Contains(f))
                     .OrderByDescending(f => f.Created).ThenByDescending(f => f.Id).Take(3))
            chosen.Add(fact);
        if (past)
        {
            foreach (var fact in rows.Where(f => !f.IsCurrent && VisibleTo(f, soul) && Mentions(f.Property, message)).OrderBy(f => f.Id))
                chosen.Add(fact);
        }

        var lines = new List<string>();
        int used = 0;
        foreach (var fact in chosen)
        {
            var line = Line(fact);
            int extra = (lines.Count == 0 ? FactHeader.Length + 1 : 1) + line.Length;
            if (used + extra > budgetChars) continue;
            lines.Add(line);
            used += extra;
        }
        return lines.Count == 0 ? "" : FactHeader + "\n" + string.Join("\n", lines);
    }

    private static bool VisibleTo(Fact fact, string? soul) =>
        fact.Soul.Length == 0 || string.Equals(fact.Soul, Clean(soul ?? ""), StringComparison.Ordinal);

    private static string Line(Fact fact) =>
        fact.IsCurrent
            ? $"- {fact.Subject}, {fact.Property}: {fact.Value}"
            : $"- {fact.Subject} used to, {fact.Property}: {fact.Value}";

    private static void EnsurePastColumn(SqliteConnection db)
    {
        using var info = db.CreateCommand();
        info.CommandText = "PRAGMA table_info(facts);";
        using var rows = info.ExecuteReader();
        var names = new List<string>();
        while (rows.Read()) names.Add(rows.GetString(1));
        rows.Close();
        if (!names.Contains("past"))
            Execute(db, "ALTER TABLE facts ADD COLUMN past INTEGER NOT NULL DEFAULT 0;");
    }

    private static List<Fact> ReadFacts(SqliteConnection db, SqliteTransaction? tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id, subject, property, value, source_line, soul, past, pinned, created, replaced_by
            FROM facts ORDER BY id;
            """;
        using var rows = cmd.ExecuteReader();
        var list = new List<Fact>();
        while (rows.Read())
        {
            list.Add(new Fact(
                rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetString(4),
                rows.GetString(5), rows.GetInt64(6) != 0, rows.GetInt64(7) != 0, rows.GetString(8),
                rows.IsDBNull(9) ? null : rows.GetInt64(9)));
        }
        return list;
    }

    private static long InsertFact(SqliteConnection db, SqliteTransaction tx, string subject, string property,
        string value, string source, string soul, bool past, bool pinned, long? replacedBy, string created)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO facts (subject, property, value, said_by, soul, conversation, created, replaced_by, pinned, source_line, past)
            VALUES ($subject, $property, $value, 'person', $soul, '', $created, $replaced, $pinned, $source, $past);
            """;
        cmd.Parameters.AddWithValue("$subject", subject);
        cmd.Parameters.AddWithValue("$property", property);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.Parameters.AddWithValue("$soul", soul);
        cmd.Parameters.AddWithValue("$created", created);
        cmd.Parameters.AddWithValue("$replaced", replacedBy is long id ? id : DBNull.Value);
        cmd.Parameters.AddWithValue("$pinned", pinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$past", past ? 1 : 0);
        cmd.ExecuteNonQuery();
        using var idCmd = db.CreateCommand();
        idCmd.Transaction = tx;
        idCmd.CommandText = "SELECT last_insert_rowid();";
        return Convert.ToInt64(idCmd.ExecuteScalar());
    }

    private static void Supersede(SqliteConnection db, SqliteTransaction tx, long oldId, long newId)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE facts SET replaced_by = $new, pinned = 0 WHERE id = $old;";
        cmd.Parameters.AddWithValue("$new", newId);
        cmd.Parameters.AddWithValue("$old", oldId);
        cmd.ExecuteNonQuery();
    }

    private static void UpdateFlags(SqliteConnection db, SqliteTransaction tx, long id, bool pinned, string source)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE facts SET pinned = $pinned, source_line = $source WHERE id = $id;";
        cmd.Parameters.AddWithValue("$pinned", pinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    private static void SetPast(SqliteConnection db, SqliteTransaction tx, long id, string source)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE facts SET past = 1, pinned = 0, source_line = $source WHERE id = $id;";
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        if (max > 0 && char.IsLowSurrogate(text[max])) max--;
        return max <= 0 ? "" : text[..max];
    }

    private static string AliasStem(string word)
    {
        word = word switch
        {
            "favourite" or "favourites" => "favorite",
            _ => word,
        };
        if (word.Length > 5 && word.EndsWith("ing")) return word[..^3];
        if (word.Length > 4 && word.EndsWith("ed")) return word[..^2];
        if (word.Length > 4 && word.EndsWith('s')) return word[..^1];
        return word;
    }

    private static string AliasWords(string text)
    {
        var parts = text.Split(' ');
        for (int i = 0; i < parts.Length; i++)
        {
            var core = parts[i].Trim();
            var alias = core switch
            {
                "favourite" or "favourites" => "favorite",
                _ => core,
            };
            if (!string.Equals(alias, core, StringComparison.Ordinal))
                parts[i] = parts[i].Replace(core, alias);
        }
        return string.Join(' ', parts);
    }

    private static bool HasWord(string text, string word)
    {
        int start = 0;
        while ((start = text.IndexOf(word, start, StringComparison.Ordinal)) >= 0)
        {
            int end = start + word.Length;
            bool left = start == 0 || !char.IsLetter(text[start - 1]);
            bool right = end >= text.Length || !char.IsLetter(text[end]);
            if (left && right) return true;
            start = end;
        }
        return false;
    }
}
