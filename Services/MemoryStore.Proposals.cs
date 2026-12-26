using Microsoft.Data.Sqlite;

namespace TalkBuddy.Services;

public sealed partial class MemoryStore
{
    /// <summary>A fact TalkBuddy noticed and has not saved. Accepting it is what writes the fact.</summary>
    public sealed record Proposal(
        long Id, string Subject, string Property, string Value, string Source, bool Past, string Created)
    {
        public string Label => (Past ? "used to · " : "") + $"{Subject}, {Property}: {Value}";
    }

    /// <summary>Raised after the store lock, when the waiting list changes.</summary>
    public event Action? ProposalsChanged;

    public IReadOnlyList<Proposal> ListPending()
    {
        lock (_gate)
        {
            using var db = Open();
            return ReadPending(db, null);
        }
    }

    /// <summary>
    /// Adds suggestions that are not already waiting, and not already the current fact.
    /// Returns how many were added. A duplicate of the current value is left out.
    /// </summary>
    public int OfferAll(IReadOnlyList<FactSuggest.Offer>? offers)
    {
        if (offers is null || offers.Count == 0) return 0;
        int added;
        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            var pending = ReadPending(db, tx);
            var facts = ReadFacts(db, tx);
            added = 0;
            foreach (var offer in offers)
            {
                var subject = Cut(Clean(offer.Subject), 80);
                var property = Cut(Clean(offer.Property), 80);
                var value = Cut(Clean(offer.Value), 500);
                var source = Cut(Clean(offer.Source), 500);
                if (subject.Length == 0 || property.Length == 0 || value.Length == 0) continue;
                if (source.Length == 0) source = Cut($"{subject}, {property}: {value}", 500);
                if (pending.Any(row => SamePending(row, subject, property, value, offer.Past))) continue;
                if (facts.Any(fact => SameKey(fact, subject, property, "")
                    && string.Equals(fact.Value, value, StringComparison.Ordinal)
                    && (offer.Past ? !fact.IsCurrent : fact.IsCurrent)))
                    continue;

                var created = Now();
                long id = InsertProposal(db, tx, subject, property, value, source, offer.Past, created);
                pending.Add(new Proposal(id, subject, property, value, source, offer.Past, created));
                added++;
            }
            tx.Commit();
        }
        if (added > 0) ProposalsChanged?.Invoke();
        return added;
    }

    /// <summary>Saves one waiting suggestion through <see cref="Remember"/> and removes it from the list.</summary>
    public Remembered AcceptPending(long id)
    {
        Proposal row;
        lock (_gate)
        {
            using var db = Open();
            row = FindPending(db, null, id) ?? throw new InvalidOperationException("That suggestion is already gone.");
        }
        var saved = Remember(row.Subject, row.Property, row.Value, row.Source, "", row.Past, false);
        lock (_gate)
        {
            using var db = Open();
            DeleteProposal(db, null, id);
        }
        ProposalsChanged?.Invoke();
        return saved;
    }

    /// <summary>Drops one waiting suggestion. No fact is written.</summary>
    public void DismissPending(long id)
    {
        int gone;
        lock (_gate)
        {
            using var db = Open();
            gone = DeleteProposal(db, null, id);
        }
        if (gone > 0) ProposalsChanged?.Invoke();
    }

    private static bool SamePending(Proposal row, string subject, string property, string value, bool past) =>
        SubjectKey(row.Subject) == SubjectKey(subject)
        && PropertyKey(row.Property) == PropertyKey(property)
        && string.Equals(row.Value, value, StringComparison.Ordinal)
        && row.Past == past;

    private static List<Proposal> ReadPending(SqliteConnection db, SqliteTransaction? tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id, subject, property, value, source, past, created
            FROM proposals ORDER BY id;
            """;
        using var rows = cmd.ExecuteReader();
        var list = new List<Proposal>();
        while (rows.Read())
        {
            list.Add(new Proposal(
                rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                rows.GetString(4), rows.GetInt64(5) != 0, rows.GetString(6)));
        }
        return list;
    }

    private static Proposal? FindPending(SqliteConnection db, SqliteTransaction? tx, long id) =>
        ReadPending(db, tx).FirstOrDefault(row => row.Id == id);

    private static long InsertProposal(SqliteConnection db, SqliteTransaction tx, string subject, string property,
        string value, string source, bool past, string created)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO proposals (subject, property, value, source, past, created)
            VALUES ($subject, $property, $value, $source, $past, $created);
            """;
        cmd.Parameters.AddWithValue("$subject", subject);
        cmd.Parameters.AddWithValue("$property", property);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$past", past ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", created);
        cmd.ExecuteNonQuery();
        using var idCmd = db.CreateCommand();
        idCmd.Transaction = tx;
        idCmd.CommandText = "SELECT last_insert_rowid();";
        return Convert.ToInt64(idCmd.ExecuteScalar());
    }

    private static int DeleteProposal(SqliteConnection db, SqliteTransaction? tx, long id)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM proposals WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery();
    }
}
