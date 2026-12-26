using System.Text.Json;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TalkBuddy.Controls;
using TalkBuddy.Models;
using TalkBuddy.Services;
using TalkBuddy.ViewModels;
using TalkBuddy.Views;
using System.Text;

// Isolated fixtures only: these checks never open the user's real notes/settings or load a model.
if (args is ["--append-fixture", var notesPath, var readyPath, var startPath])
{
    File.WriteAllText(readyPath, "ready");
    if (!SpinWait.SpinUntil(() => File.Exists(startPath), TimeSpan.FromSeconds(15)))
        throw new TimeoutException("Append fixture did not start.");
    var store = new NotesStore(notesPath);
    for (int i = 0; i < 25; i++) store.Add($"process {Environment.ProcessId}, note {i}");
    return;
}
var failures = new List<string>();
var checks = new List<(string Name, Action Run)>
{
    ("A failed disk write keeps the original notes and releases the lock for retry", () =>
    {
        using var f = new Fixture();
        var snapshot = f.Store.Add("original note");
        using (var blocked = new FileStream(f.Path + ".tmp", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Expect<IOException>(() => f.Store.Update(snapshot, snapshot.Entries[0], "replacement"));
        Require(File.ReadAllText(f.Path) == snapshot.Content, "Failed replacement damaged the original notes.");
        var updated = f.Store.Update(snapshot, snapshot.Entries[0], "retry succeeded");
        Require(updated.Entries[0].Text == "retry succeeded", "Lock was not released after a write error.");
    }),
    ("Stop cancels the LLamaSharp tool runner's simulated typing", () =>
    {
        using var f = new Fixture();
        var settings = new AppSettings();
        var runner = new GbnfAgentRunner(null, new ToolExecutor(settings, f.Store), settings);
        using var stop = new CancellationTokenSource();
        var received = new StringBuilder();
        runner.OnToken += token => { received.Append(token); stop.Cancel(); };
        var method = typeof(GbnfAgentRunner).GetMethod("StreamMessageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task)method.Invoke(runner, new object[] { "A long reply that should stop immediately.", stop.Token })!;
        Expect<OperationCanceledException>(() => task.GetAwaiter().GetResult());
        Require(received.ToString() == "A lo", "Simulated typing continued after Stop.");
    }),
    ("A pre-cancelled typing turn emits no text", () =>
    {
        using var f = new Fixture();
        var settings = new AppSettings();
        var runner = new GbnfAgentRunner(null, new ToolExecutor(settings, f.Store), settings);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        int count = 0;
        runner.OnToken += _ => count++;
        var method = typeof(GbnfAgentRunner).GetMethod("StreamMessageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task)method.Invoke(runner, new object[] { "No text expected.", stop.Token })!;
        Expect<OperationCanceledException>(() => task.GetAwaiter().GetResult());
        Require(count == 0, "Cancelled turn emitted a token.");
    }),
    ("An unreadable notes path is an error, not empty memory", () =>
    {
        using var f = new Fixture();
        Directory.CreateDirectory(f.Path);
        Expect<UnauthorizedAccessException>(() => f.Store.Load());
    }),
    ("Carriage-return-only note text keeps words separated", () =>
    {
        using var f = new Fixture();
        Require(f.Store.Add("first\rsecond").Entries[0].Text == "first second", "Carriage return joined two words.");
    }),
    ("Separate TalkBuddy processes cannot lose each other's notes", () =>
    {
        using var f = new Fixture();
        var startPath = f.Path + ".start";
        using var first = StartAppendProcess(f.Path, f.Path + ".first.ready", startPath);
        using var second = StartAppendProcess(f.Path, f.Path + ".second.ready", startPath);
        try
        {
            Require(SpinWait.SpinUntil(() => File.Exists(f.Path + ".first.ready") && File.Exists(f.Path + ".second.ready"),
                TimeSpan.FromSeconds(15)), "Child appenders did not become ready.");
            File.WriteAllText(startPath, "start");
            Require(first.WaitForExit(15_000) && second.WaitForExit(15_000), "Child appenders hung.");
            Require(first.ExitCode == 0 && second.ExitCode == 0,
                "An app instance failed saving notes: " + first.StandardError.ReadToEnd() + second.StandardError.ReadToEnd());
            Require(f.Store.Load().Entries.Count == 50, "One app instance overwrote another's notes.");
        }
        finally
        {
            if (!first.HasExited) { first.Kill(); first.WaitForExit(); }
            if (!second.HasExited) { second.Kill(); second.WaitForExit(); }
        }
    }),
    ("Reading empty memory creates no notes file", () =>
    {
        using var f = new Fixture();
        Require(f.Store.Load().Entries.Count == 0 && f.Store.ReadForModel() == "No notes saved yet.", "Wrong empty state.");
        Require(!File.Exists(f.Path), "A read created a notes file.");
    }),
    ("Existing dated and hand-edited notes load without migration", () =>
    {
        using var f = new Fixture();
        const string original = "- [2026-07-12] Tea, please.\r\n\r\nA hand-written note: 世界 😄\n";
        File.WriteAllText(f.Path, original);
        var snapshot = f.Store.Load();
        Require(snapshot.Content == original && File.ReadAllText(f.Path) == original, "Loading modified the file.");
        Require(snapshot.Entries.Count == 2 && snapshot.Entries[0].DateLabel == "2026-07-12", "Legacy notes not parsed.");
        Require(snapshot.Entries[1].Text == "A hand-written note: 世界 😄", "Hand-edited note lost.");
    }),
    ("Editing keeps the date and every other note unchanged", () =>
    {
        using var f = new Fixture();
        File.WriteAllText(f.Path, "- [2026-07-12] Original\r\n\r\nUntouched 世界\n");
        var snapshot = f.Store.Load();
        f.Store.Update(snapshot, snapshot.Entries[0], "New preference");
        Require(File.ReadAllText(f.Path) == "- [2026-07-12] New preference\r\n\r\nUntouched 世界\n", "Edit changed unrelated content.");
    }),
    ("Deleting first, middle, and last notes preserves surrounding text", () =>
    {
        foreach (int index in new[] { 0, 1, 2 })
        {
            using var f = new Fixture();
            const string original = "first\r\nmiddle\nlast";
            File.WriteAllText(f.Path, original);
            var snapshot = f.Store.Load();
            var updated = f.Store.Delete(snapshot, snapshot.Entries[index]);
            string[] expected = ["middle\nlast", "first\r\nlast", "first\r\nmiddle\n"];
            Require(updated.Content == expected[index], "Delete removed unrelated content.");
        }
    }),
    ("Adding a note repairs a missing final newline", () =>
    {
        using var f = new Fixture();
        File.WriteAllText(f.Path, "hand-written note");
        var snapshot = f.Store.Add("new note");
        Require(snapshot.Entries.Count == 2 && snapshot.Entries[0].Text == "hand-written note" && snapshot.Entries[1].Text == "new note", "Notes were joined together.");
    }),
    ("The 8,000-character cap counts Unicode text rather than UTF-8 bytes", () =>
    {
        using var f = new Fixture();
        int addedLength = $"- [{DateTime.Now:yyyy-MM-dd}] x{Environment.NewLine}".Length;
        File.WriteAllText(f.Path, new string('界', NotesStore.MaxNotesChars - addedLength - 1) + "\n");
        var snapshot = f.Store.Add("x");
        Require(snapshot.Content.Length == NotesStore.MaxNotesChars, "Exact character limit rejected.");
        Expect<InvalidOperationException>(() => f.Store.Add("y"));
        Require(File.ReadAllText(f.Path) == snapshot.Content, "Full memory was modified.");
    }),
    ("Empty notes and notes exceeding the shared budget are rejected without truncation", () =>
    {
        using var f = new Fixture();
        Expect<ArgumentException>(() => f.Store.Add(" \r\n "));
        Expect<InvalidOperationException>(() => f.Store.Add(new string('x', NotesStore.MaxNotesChars + 1)));
        Require(!File.Exists(f.Path), "Rejected note was written.");
        Require(f.Store.Add(" first\nsecond\r\nthird ").Entries[0].Text == "first second third", "Multiline normalization changed.");
    }),
    ("Long memories can use the shared budget and edits reclaim their own space", () =>
    {
        using var f = new Fixture();
        var longMemory = new string('x', 2_177);
        var snapshot = f.Store.Add(longMemory);
        Require(snapshot.Entries.Single().Text == longMemory, "Long memory was truncated.");
        int capacity = NotesStore.AvailableCharacters(snapshot, snapshot.Entries[0]);
        var expanded = new string('界', capacity);
        snapshot = f.Store.Update(snapshot, snapshot.Entries[0], expanded);
        Require(snapshot.Content.Length == NotesStore.MaxNotesChars && snapshot.Entries.Single().Text == expanded,
            "Editing did not reuse the current note's budget correctly.");
        Require(NotesStore.AvailableCharacters(snapshot) == 0, "Full memory advertised more space.");
    }),
    ("Oversized existing notes can still be shortened or deleted", () =>
    {
        using var f = new Fixture();
        File.WriteAllText(f.Path, new string('x', 9_000) + "\nsmall\n");
        var snapshot = f.Store.Load();
        snapshot = f.Store.Update(snapshot, snapshot.Entries[0], "shortened");
        Require(snapshot.Entries[1].Text == "small", "Shortening removed other notes.");
        snapshot = f.Store.Delete(snapshot, snapshot.Entries[0]);
        Require(snapshot.Entries.Count == 1 && snapshot.Entries[0].Text == "small", "Delete failed.");
    }),
    ("A stale edit or delete cannot overwrite a note added by the model", () =>
    {
        using var f = new Fixture();
        var stale = f.Store.Add("original");
        new NotesStore(f.Path).Add("model added this");
        Expect<NotesStore.ChangedException>(() => f.Store.Update(stale, stale.Entries[0], "stale edit"));
        Expect<NotesStore.ChangedException>(() => f.Store.Delete(stale, stale.Entries[0]));
        Require(f.Store.Load().Entries.Select(n => n.Text).SequenceEqual(new[] { "original", "model added this" }), "Concurrent note lost.");
    }),
    ("Concurrent store instances keep every addition", () =>
    {
        using var f = new Fixture();
        Parallel.For(0, 60, i => new NotesStore(f.Path).Add($"note {i}"));
        var snapshot = f.Store.Load();
        Require(snapshot.Entries.Count == 60 && snapshot.Entries.Select(n => n.Text).Distinct().Count() == 60, "Concurrent writes lost notes.");
        Require(!File.Exists(f.Path + ".tmp"), "Temporary file left after successful save.");
    }),
    ("Long agent notes retain truncation behavior without splitting an emoji", () =>
    {
        using var f = new Fixture();
        var executor = new ToolExecutor(new AppSettings(), f.Store);
        var note = new string('x', NotesStore.MaxAgentNoteChars - 1) + "😄 more text";
        var result = executor.Execute("save_note", JsonSerializer.Serialize(new { note }));
        Require(result.StartsWith("Noted: ") && f.Store.Load().Entries[0].Text == new string('x', 499), "Tool split a surrogate pair or changed its length limit.");
    }),
    ("A full store gives the agent a useful error without claiming success", () =>
    {
        using var f = new Fixture();
        var original = new string('x', NotesStore.MaxNotesChars);
        File.WriteAllText(f.Path, original);
        var result = new ToolExecutor(new AppSettings(), f.Store).Execute("save_note", "{\"note\":\"more\"}");
        Require(result.Contains("Memory") && !result.StartsWith("Noted:") && File.ReadAllText(f.Path) == original, "Full memory reported success or changed existing notes.");
    }),
    ("Agent tools and the panel read and edit the same store", () =>
    {
        using var f = new Fixture();
        var executor = new ToolExecutor(new AppSettings(), f.Store);
        var result = executor.Execute("save_note", JsonSerializer.Serialize(new { note = "I prefer tea." }));
        Require(result == "Noted: I prefer tea.", "save_note contract changed.");
        var snapshot = f.Store.Load();
        f.Store.Update(snapshot, snapshot.Entries[0], "I prefer coffee.");
        Require(executor.Execute("read_notes", "{}").Contains("I prefer coffee."), "Tool did not read the edited note.");
        snapshot = f.Store.Load();
        f.Store.Delete(snapshot, snapshot.Entries[0]);
        Require(executor.Execute("read_notes", "{}") == "No notes saved yet.", "Tool still sees the deleted note.");
    }),
    ("Saved notes are mirrored and sent with the newest message, newest kept when the budget is tight", () =>
    {
        using var f = new Fixture();
        var dbPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "memory.db");
        var seen = new MemoryStore(dbPath);
        int changes = 0;
        f.Store.Changed += () => changes++;
        f.Store.Add("I live in Gridania");
        f.Store.Add("Call me Blue");
        Require(changes == 2, "A saved note did not announce itself.");
        Require(seen.TryReplaceNotes(f.Store.Load()) && seen.FactCount == 0, "Notes did not mirror, or a fact was invented.");
        var block = seen.RecallText(MemoryStore.BudgetChars(4096));
        Require(block.StartsWith(MemoryStore.RecallHeader) && block.IndexOf("Gridania") < block.IndexOf("Blue"),
            "Recall dropped a note or put the newest one first.");
        Require(MemoryStore.BudgetChars(4096) == MemoryStore.MinRecallChars
            && MemoryStore.BudgetChars(32_768) == MemoryStore.MaxRecallChars
            && MemoryStore.BudgetChars(0) == MemoryStore.MinRecallChars, "The recall budget left its range.");

        var tight = new MemoryStore(dbPath + ".tight");
        tight.ReplaceNotes(f.Store.Load());
        var onlyNewest = tight.RecallText(MemoryStore.RecallHeader.Length + 40);
        Require(onlyNewest.Contains("Call me Blue") && !onlyNewest.Contains("Gridania"), "A tight budget kept an older note.");

        var longNote = "Please remember " + new string('x', 1800) + " \U0001F338 end";
        f.Store.Add(longNote);
        var crowded = new MemoryStore(dbPath + ".long");
        crowded.ReplaceNotes(f.Store.Load());
        var shortened = crowded.RecallText(MemoryStore.MinRecallChars);
        Require(shortened.Contains("(shortened)") && !shortened.Contains("\U0001F338"), "A long note was sent whole, or cut through the emoji.");
        Require(!shortened.EndsWith(" ") && shortened.IndexOf('\uD83C') < 0, "A shortened note ends on half an emoji.");

        var history = new List<ConversationMessage>
        {
            new(MessageRole.System, "Soul prompt"),
            new(MessageRole.User, "older question"),
            new(MessageRole.Assistant, "older reply"),
            new(MessageRole.User, "newest question"),
        };
        var sent = MemoryStore.Apply(history, block);
        Require(sent[0].Content == "Soul prompt" && sent[1].Content == "older question" && sent[2].Content == "older reply",
            "Recall rewrote an older turn.");
        Require(sent[3].Content.StartsWith(MemoryStore.RecallHeader) && sent[3].Content.EndsWith("newest question"),
            "The newest message did not carry the notes and then the question.");
        Require(MemoryStore.Apply(history, "")[3].Content == "newest question", "An empty recall changed the question.");
        Require(history[3].Content == "newest question", "Recall wrote into the saved conversation.");
    }),
    ("Explicit facts keep each property, and a past value stays behind the current one", () =>
    {
        using var f = new Fixture();
        var db = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "facts.db");
        var store = new MemoryStore(db);
        store.Remember("you", "lives in", "Gridania", "I live in Gridania", "", false, false);
        store.Remember("you", "from", "Ul'dah", "I'm from Ul'dah", "", false, false);
        Require(store.ListFacts().Count(fact => fact.IsCurrent) == 2, "Two properties collapsed into one fact.");
        Require(MemoryStore.PropertyKey("lives") == MemoryStore.PropertyKey("live")
            && MemoryStore.PropertyKey("from") == "from"
            && MemoryStore.PropertyKey("favourite") == MemoryStore.PropertyKey("favorite")
            && MemoryStore.PropertyKey("colour") != MemoryStore.PropertyKey("color"),
            "Property names were aliased too widely, or a real pair was missed.");
        Require(MemoryStore.Mentions("lives in", "where do I live") && !MemoryStore.Mentions("from", "where do I live"),
            "A home question matched the wrong property.");

        store.Remember("you", "lives in", "Boston", "I live in Boston", "", false, false);
        store.Remember("you", "lives in", "Limsa", "Actually, I live in Limsa now", "", false, false);
        var home = store.RecallText(2000, "where do I live");
        Require(home.Contains("Limsa") && !home.Contains("Boston"), "The current home was not the one recalled.");
        var earlier = store.RecallText(2000, "where did I used to live");
        Require(earlier.Contains("Boston") && earlier.Contains("Limsa"), "Asking about the past left the earlier home out.");
        store.Remember("you", "lives in", "Ul'dah", "I used to live in Ul'dah", "", true, false);
        Require(store.ListFacts().Single(fact => fact.IsCurrent && fact.Property == "lives in").Value == "Limsa",
            "Saying somewhere used to be home replaced the current home.");
        Require(store.RecallText(2000, "where did I live").Contains("used to, lives in: Ul'dah"),
            "An explicit past home was dropped.");

        var favourite = new MemoryStore(db + ".fav");
        favourite.Remember("you", "favourite snack", "cake", null, "", false, false);
        Require(favourite.RecallText(2000, "what is my favorite snack").Contains("cake"),
            "favourite did not match a message that says favorite.");

        var asked = new List<ConversationMessage>
        {
            new(MessageRole.User, "notes about a city\r\nUSER'S REQUEST:\r\nwhere do I live"),
        };
        Require(MemoryStore.QuestionOf(asked) == "where do I live", "The question after an attached document was missed.");
    }),
    ("A soul-only fact stays with that soul, and a pinned fact rides the system message once", () =>
    {
        using var f = new Fixture();
        var db = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "soul.db");
        var store = new MemoryStore(db);
        store.Remember("you", "name", "Blue", "Call me Blue", "Clyde", false, false);
        store.Remember("you", "drink", "tea", "I drink tea", "", false, false);
        Require(!store.RecallText(2000, "what is my name", "Luna").Contains("Blue"), "Clyde's fact showed up for another soul.");
        Require(store.RecallText(2000, "what is my name", "Clyde").Contains("Blue"), "Clyde's fact was hidden from Clyde.");
        Require(store.RecallText(2000, "hello", "Luna").Contains("tea"), "A shared fact stayed with one soul.");

        var pins = new MemoryStore(db + ".pin");
        pins.Remember("you", "name", "Blue", "Call me Blue", "", false, true);
        Require(pins.PinnedBlock("Luna").Contains(MemoryStore.PinnedHeader) && pins.PinnedBlock("Luna").Contains("you, name: Blue"),
            "A pinned name was left out of the every-chat block.");
        Require(!pins.RecallText(2000, "what is my name").Contains("name: Blue"), "A pinned fact was repeated beside the message.");
        f.Store.Add("Call me Blue");
        pins.ReplaceNotes(f.Store.Load());
        var beside = pins.RecallText(2000, "hello");
        Require(beside.Contains(MemoryStore.FactHeader) == false && beside.Contains("Call me Blue"),
            "A note disappeared beside a pinned fact, or the pin leaked into the message.");

        var history = new List<ConversationMessage>
        {
            new(MessageRole.System, "Soul prompt"),
            new(MessageRole.User, "older question"),
            new(MessageRole.Assistant, "older reply"),
            new(MessageRole.User, "newest question"),
        };
        var sent = MemoryStore.Apply(history, beside, pins.PinnedBlock(null));
        Require(sent[0].Content.StartsWith("Soul prompt") && sent[0].Content.Contains(MemoryStore.PinnedHeader)
            && sent[0].Content.Contains("you, name: Blue"), "The pin did not follow the soul prompt.");
        Require(sent[1].Content == "older question" && sent[2].Content == "older reply", "A pin rewrote an older turn.");
        Require(sent[3].Content.Contains("Call me Blue") && sent[3].Content.EndsWith("newest question")
            && !sent[3].Content.Contains(MemoryStore.PinnedHeader), "The message block repeated the pin.");
        Require(history[0].Content == "Soul prompt" && history[3].Content == "newest question", "Recall wrote into the saved conversation.");
        var twice = MemoryStore.Apply(sent, "", pins.PinnedBlock(null));
        Require(twice[0].Content.IndexOf(MemoryStore.PinnedHeader, StringComparison.Ordinal)
            == twice[0].Content.LastIndexOf(MemoryStore.PinnedHeader, StringComparison.Ordinal),
            "The same pin was added to the prompt a second time.");
    }),
    ("Forgetting the current value restores the previous one, and forgetting facts leaves notes", () =>
    {
        using var f = new Fixture();
        var db = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "forget.db");
        var store = new MemoryStore(db);
        store.Remember("you", "lives in", "Boston", null, "", false, false);
        var limsa = store.Remember("you", "lives in", "Limsa", null, "", false, false);
        Require(limsa.KeptPrevious, "Replacing a home did not keep the previous one.");
        store.Forget(limsa.Fact.Id);
        Require(store.ListFacts().Single(fact => fact.IsCurrent).Value == "Boston",
            "Forgetting the current home did not bring the previous one back.");
        f.Store.Add("keep this note");
        store.ReplaceNotes(f.Store.Load());
        store.ForgetAllFacts();
        Require(store.FactCount == 0 && store.RecallText(2000).Contains("keep this note"),
            "Forgetting facts removed a note, or left a fact behind.");
        store.Remember("you", "lives in", "Gridania", null, "", false, false);
        var both = store.RecallText(2000, "hello");
        Require(both.IndexOf(MemoryStore.FactHeader, StringComparison.Ordinal) >= 0
            && both.IndexOf(MemoryStore.FactHeader, StringComparison.Ordinal) < both.IndexOf(MemoryStore.RecallHeader, StringComparison.Ordinal)
            && both.Contains("Gridania") && both.Contains("keep this note"),
            "A small fact and its note were not sent together, facts first.");
    }),
    ("A suggestion stays a suggestion until it is accepted, and a scene is left alone", () =>
    {
        FactSuggest.Offer One(string message)
        {
            var found = FactSuggest.FromMessage(message);
            Require(found.Count == 1, $"Expected one suggestion from: {message}");
            return found[0];
        }
        var live = One("I live in Gridania");
        Require(live.Subject == "you" && live.Property == "lives in" && live.Value == "Gridania"
            && live.Source == "I live in Gridania" && !live.Past, "A home was not read in the person's words.");
        var two = FactSuggest.FromMessage("I live in Gridania. Call me Blue.");
        Require(two.Count == 2 && two[0].Property == "lives in" && two[0].Value == "Gridania"
            && two[1].Property == "name" && two[1].Value == "Blue" && two[1].Source == "Call me Blue",
            "Two short sentences did not become two suggestions.");
        var used = One("I used to live in Boston");
        Require(used.Past && used.Property == "lives in" && used.Value == "Boston", "An earlier home was read as the current one.");
        var moved = One("Actually, I live in Limsa now");
        Require(!moved.Past && moved.Value == "Limsa" && moved.Property == "lives in" && moved.Source.Contains("Actually"),
            "Moving home kept the word now, or dropped the sentence.");
        Require(One("I'm from Ul'dah").Property == "from" && One("I'm from Ul'dah").Value == "Ul'dah",
            "Where someone is from was stored as where they live.");
        Require(One("I am from Gridania").Property == "from" && One("I am from Gridania").Value == "Gridania",
            "I am from was missed.");
        var curly = One("I\u2019m from Ul\u2019dah");
        Require(curly.Property == "from" && curly.Value == "Ul'dah", "A curly apostrophe hid where someone is from.");
        var favourite = One("my favourite tea is jasmine");
        Require(favourite.Property == "favourite tea" && favourite.Value == "jasmine", "favourite was rewritten or missed.");
        var colour = One("my favorite colour is blue");
        Require(colour.Property == "favorite colour" && colour.Value == "blue", "colour was rewritten or missed.");
        Require(One("I prefer short answers").Property == "prefer" && One("I prefer short answers").Value == "short answers",
            "A preference was missed.");
        Require(One("I prefer one two three four five six seven eight nine").Value
            == "one two three four five six seven eight", "A long preference was stored whole.");
        Require(One("Call me Blue Berry the Very Best").Value == "Blue Berry the Very", "A long name was stored whole.");
        Require(One("I live in Gridania, near the plaza").Value == "Gridania", "A home kept the words after the comma.");
        Require(One("I live in Gridania and I like tea").Value == "Gridania", "A home kept the next thought.");
        Require(One("my name is Blue").Property == "name" && One("my name is Blue").Value == "Blue", "A name was missed.");
        Require(One("I live in Castlemore").Value == "Castlemore", "A place that merely starts with a scene word was dropped.");
        Require(FactSuggest.FromMessage("I attack the goblin").Count == 0, "A fight was stored as a fact.");
        Require(FactSuggest.FromMessage("My character lives in Ul'dah").Count == 0, "A character was stored as the person.");
        Require(FactSuggest.FromMessage("*I live in Gridania*").Count == 0, "A scene in asterisks was stored.");
        Require(FactSuggest.FromMessage("\"I live in Gridania\"").Count == 0, "A quoted line was stored.");
        Require(FactSuggest.FromMessage("I live in Gridania. Call me Blue. I prefer tea.").Count == 0,
            "A long message was mined for facts.");
        Require(FactSuggest.FromMessage("I live in " + new string('a', 400)).Count == 0, "A huge message was mined for facts.");
        Require(FactSuggest.FromMessage("I live in Gridania. I roll the dice.").Count == 0, "A scene in the next sentence was still mined.");
        Require(FactSuggest.FromMessage("Where do I live in Gridania?").Count == 0, "A question was stored as a fact.");

        using var f = new Fixture();
        f.Store.Add("keep this note");
        var db = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "suggest.db");
        var store = new MemoryStore(db);
        store.ReplaceNotes(f.Store.Load());
        int raised = 0;
        store.ProposalsChanged += () => raised++;
        Require(store.OfferAll(FactSuggest.FromMessage("I live in Gridania")) == 1 && store.FactCount == 0,
            "Offering a home saved it, or offered nothing.");
        Require(raised == 1, "A new suggestion did not announce itself.");
        Require(store.OfferAll(FactSuggest.FromMessage("I live in Gridania")) == 0 && raised == 1,
            "The same suggestion was offered twice.");
        store.Remember("you", "from", "Ul'dah", "I'm from Ul'dah", "", false, false);
        Require(store.OfferAll(FactSuggest.FromMessage("I'm from Ul'dah")) == 0,
            "A fact that is already saved was offered again.");
        var home = store.ListPending().Single();
        Require(home.Value == "Gridania" && home.Source == "I live in Gridania" && !home.Past, "The waiting home was rewritten.");
        var accepted = store.AcceptPending(home.Id);
        Require(!accepted.Fact.Pinned && accepted.Fact.Value == "Gridania" && accepted.Fact.Soul.Length == 0
            && store.ListPending().Count == 0 && store.ListFacts().Single(fact => fact.IsCurrent && fact.Property == "lives in").Value == "Gridania",
            "Accepting a suggestion did not save it as a fact.");
        Require(store.OfferAll(FactSuggest.FromMessage("Actually, I live in Limsa now")) == 1, "A new home was not offered.");
        var replaced = store.AcceptPending(store.ListPending().Single().Id);
        Require(replaced.KeptPrevious && store.ListFacts().Single(fact => fact.IsCurrent && fact.Property == "lives in").Value == "Limsa",
            "Accepting a new home did not keep the earlier one.");
        Require(store.OfferAll(FactSuggest.FromMessage("Call me Blue")) == 1, "A name was not offered.");
        store.DismissPending(store.ListPending().Single().Id);
        Require(store.ListPending().Count == 0 && !store.ListFacts().Any(fact => fact.Property == "name"),
            "Skipping a suggestion saved it.");
        Require(store.OfferAll(FactSuggest.FromMessage("I used to live in Boston")) == 1, "An earlier home was not offered.");
        var past = store.AcceptPending(store.ListPending().Single().Id);
        Require(past.Fact.Past && store.ListFacts().Single(fact => fact.IsCurrent && fact.Property == "lives in").Value == "Limsa"
            && store.RecallText(2000, "where did I live").Contains("Boston"),
            "An accepted earlier home replaced the current one.");
        Require(store.OfferAll(FactSuggest.FromMessage("I prefer tea")) == 1, "A preference was not offered.");
        store.ForgetAllFacts();
        Require(store.FactCount == 0 && store.ListPending().Count == 1
            && store.ListPending().Single().Property == "prefer"
            && f.Store.Load().Entries.Single().Text == "keep this note",
            "Forgetting facts removed a suggestion or a note.");
        Require(raised >= 4, "Accepting and skipping did not announce the change.");
    }),
    ("A model fact list is read, and a scene is not asked", () =>
    {
        Require(FactPull.NeedsModel("I have a cat named Miso"), "A pet the short reader misses was not asked.");
        Require(!FactPull.NeedsModel("I live in Gridania"), "A home the short reader already has was asked again.");
        Require(FactPull.NeedsModel("I live in Gridania and I have a cat named Miso"),
            "A second fact after 'and' was left with the short reader.");
        Require(!FactPull.ShouldAsk("I attack the goblin"), "A fight was sent to the model.");
        Require(!FactPull.ShouldAsk("My character lives in Ul'dah"), "A character was sent to the model.");
        Require(!FactPull.ShouldAsk("*I have a cat named Miso*"), "A scene in asterisks was sent to the model.");
        Require(!FactPull.ShouldAsk("Where do I live?"), "A question was sent to the model.");
        Require(!FactPull.ShouldAsk("I live in " + new string('a', FactPull.MaxMessageChars)), "A paste was sent to the model.");
        Require(FactPull.Due(1) && !FactPull.Due(2) && !FactPull.Due(3) && FactPull.Due(4),
            "The pull did not wait for every few messages.");

        var fenced = """
            ```json
            {"facts":[{"property":"pet","value":"Miso","past":false},{"subject":"the goblin","property":"home","value":"Ul'dah","past":false},{"property":"job","value":"nights","past":"true"}]}
            ```
            """;
        var parsed = FactPull.Parse(fenced, "I have a cat named Miso and I work nights");
        Require(parsed.Count == 2 && parsed[0].Subject == "you" && parsed[0].Property == "pet" && parsed[0].Value == "Miso" && !parsed[0].Past
            && parsed[1].Property == "job" && parsed[1].Value == "nights" && parsed[1].Past
            && parsed[0].Source.Contains("Miso"),
            "The fact list dropped a real fact, kept a character, or missed a past value.");
        Require(FactPull.Parse("not json", "I have a cat").Count == 0, "Broken JSON became a fact.");
        Require(FactPull.Parse("""{"facts":[]}""", "I have a cat").Count == 0, "An empty list became a fact.");
        Require(FactPull.Instruction("I have a cat named Miso").Contains("I have a cat named Miso"),
            "The request left out the person's message.");
        Require(FactPull.ResponseFormat()["type"]?.GetValue<string>() == "json_schema", "The fact list was not asked for as JSON.");
    }),
    ("A word in a note or a fact is found, and a tight budget still keeps the newest note", () =>
    {
        using var f = new Fixture();
        var db = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "search.db");
        var store = new MemoryStore(db);
        f.Store.Add("House key");
        f.Store.Add("Call me Blue");
        store.ReplaceNotes(f.Store.Load());
        Require(store.SearchNotePositions("house").SequenceEqual(new[] { 0 }), "The older note was not found by its word.");
        Require(store.SearchNotePositions("blu").SequenceEqual(new[] { 1 }), "A shorter word did not match the start of Blue.");
        var named = store.RecallText(MemoryStore.RecallHeader.Length + 40, "where is the house key");
        Require(named.Contains("House key") && !named.Contains("Call me Blue"), "A named note lost to a newer one.");
        var newest = store.RecallText(MemoryStore.RecallHeader.Length + 40);
        Require(newest.Contains("Call me Blue") && !newest.Contains("House key"), "A tight budget without a question dropped the newest note.");
        var wide = store.RecallText(MemoryStore.BudgetChars(4096));
        Require(wide.IndexOf("House key") < wide.IndexOf("Call me Blue"), "Notes with room were not kept in written order.");

        store.Remember("you", "lives in", "Gridania", "I live in Gridania", "", false, false);
        store.Remember("you", "drink", "tea", null, "", false, false);
        store.Remember("you", "snack", "cake", null, "", false, false);
        store.Remember("you", "pet", "cat", null, "", false, false);
        store.Remember("you", "color", "green", null, "", false, false);
        var asked = store.RecallText(2000, "tell me about Gridania");
        Require(asked.Contains("Gridania") && !asked.Contains("tea"), "A fact named by its value was missed, or an older one tagged along.");
        var favourite = store.Remember("you", "favourite snack", "cake", null, "", false, false);
        Require(store.SearchFactIds("favorite").Contains(favourite.Fact.Id), "favorite did not find favourite.");
        var pin = store.Remember("you", "name", "Blue", "Call me Blue", "", false, true);
        Require(store.SearchFactIds("blue").Contains(pin.Fact.Id)
            && !store.RecallText(2000, "what is my name").Contains("name: Blue"),
            "A pinned fact was copied onto the message.");
        store.Forget(pin.Fact.Id);
        Require(!store.SearchFactIds("blue").Contains(pin.Fact.Id), "A forgotten fact stayed searchable.");
        Require(MemoryStore.TextHasAllWords("House key", "house") && !MemoryStore.TextHasAllWords("Call me Blue", "house"),
            "A notes-only search did not use the same words.");
    }),
};

foreach (var (name, run) in checks) RunCheck(name, run);

// Load the real application styles without its startup/settings/model initialization.
AppBuilder.Configure<Application>().UseSkia().UseHarfBuzz()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
var theme = new TalkBuddy.App();
theme.Initialize();
var resources = theme.Resources;
theme.Resources = new ResourceDictionary();
Application.Current!.Resources = resources;
var styles = theme.Styles.ToArray();
theme.Styles.Clear();
foreach (var style in styles) Application.Current.Styles.Add(style);
TalkBuddy.App.ApplyTheme("Dark");
TalkBuddy.App.ApplyFontSize(14);

var uiChecks = new (string Name, Action Run)[]
{
    ("A blinking streaming cursor preserves bubble height and scroll extent", () =>
    {
        var vm = new ChatBubbleVM { Role = MessageRole.Assistant, IsStreaming = true,
            Content = string.Join("\n", Enumerable.Repeat("A fixed line of streamed reply text.", 30)) };
        var bubble = new ChatBubble { DataContext = vm };
        var scroll = new ScrollViewer { Content = bubble };
        var host = new Window { Content = scroll, Width = 700, Height = 350 };
        host.Show(); Drain(); host.UpdateLayout(); scroll.ScrollToEnd(); Drain();
        var cursor = Control<Avalonia.Controls.Shapes.Rectangle>(bubble, "BlinkRect");
        double height = bubble.Bounds.Height;
        double extent = scroll.Extent.Height;
        double offset = scroll.Offset.Y;
        var opacities = new HashSet<double>();
        bool stable = true;
        var sampling = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        sampling.Tick += (_, _) =>
        {
            host.UpdateLayout();
            opacities.Add(cursor.Opacity);
            stable &= cursor.IsVisible && Math.Abs(bubble.Bounds.Height - height) < 0.1
                && Math.Abs(scroll.Extent.Height - extent) < 0.1 && Math.Abs(scroll.Offset.Y - offset) < 0.1;
        };
        try
        {
            sampling.Start();
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(1_250));
            Dispatcher.UIThread.MainLoop(stop.Token);
            Require(opacities.Contains(0) && opacities.Contains(1), "The actual blink timer did not exercise both phases.");
            Require(stable, "Blinking changed layout or scroll position.");
        }
        finally { sampling.Stop(); vm.IsStreaming = false; host.Close(); }
    }),
    ("Long memory drafts stay inside the editor and the close prompt stays inside the window", () =>
    {
        using var f = new Fixture();
        var draft = string.Join("\n\n", Enumerable.Repeat("This is a long response with several paragraphs that should scroll inside its editor.", 30));
        var window = Open(f, draft);
        window.Close(); Drain(); window.UpdateLayout();
        var panel = Control<Border>(window, "UnsavedPanel");
        var root = (Grid)panel.Parent!;
        Require(root.Bounds.Height <= window.ClientSize.Height && panel.Bounds.Top >= 0 && panel.Bounds.Bottom <= root.Bounds.Height,
            "Long text pushed the close prompt outside the viewport.");
        Require(Control<TextBox>(window, "NoteText").Bounds.Height < window.ClientSize.Height, "Editor expanded to the entire reply.");
        if (args.Contains("--previews")) SavePreview(window, "memory-long-close.png");
        Click(window, "SaveCloseBtn");
        Require(!window.IsVisible && f.Store.Load().Entries.Single().Text == NotesStore.NormalizeText(draft), "Long response could not save and close.");
    }),
    ("An initial read error disables Save and reload recovers without losing the draft", () =>
    {
        using var f = new Fixture();
        Directory.CreateDirectory(f.Path);
        var window = Open(f, "keep this draft");
        Require(!Control<Button>(window, "SaveBtn").IsEnabled && Control<TextBlock>(window, "StatusLabel").Text!.Contains("Couldn't load"),
            "Read failure looked like empty writable memory.");
        Directory.Delete(f.Path);
        Click(window, "ReloadBtn");
        Require(Control<TextBox>(window, "NoteText").Text == "keep this draft", "Recovery lost the draft.");
        Click(window, "SaveBtn");
        Require(f.Store.Load().Entries[0].Text == "keep this draft", "Recovery could not save the draft.");
        window.Close();
    }),
    ("The smallest memory window keeps the editor usable with large text and a close warning", () =>
    {
        using var f = new Fixture();
        TalkBuddy.App.ApplyFontSize(18);
        var window = Open(f, "A draft worth keeping.");
        try
        {
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Close();
            Drain();
            window.UpdateLayout();
            if (args.Contains("--previews")) SavePreview(window, "memory-small-close.png");
            Require(Control<TextBox>(window, "NoteText").Bounds.Height >= 80, "Close warning squeezed the editor out of view.");
        }
        finally
        {
            Click(window, "DiscardCloseBtn");
            TalkBuddy.App.ApplyFontSize(14);
        }
    }),
    ("Conflict reload keeps the selected occurrence of duplicate notes", () =>
    {
        using var f = new Fixture();
        f.Store.Add("same note");
        f.Store.Add("same note");
        var window = Open(f);
        Select(window, 1);
        Edit(window, "edit the second copy");
        new NotesStore(f.Path).Add("agent addition");
        Click(window, "SaveBtn");
        Click(window, "ReloadBtn");
        Click(window, "SaveBtn");
        Require(f.Store.Load().Entries.Select(n => n.Text).SequenceEqual(new[] { "same note", "edit the second copy", "agent addition" }),
            "Reload edited the wrong duplicate.");
        window.Close();
    }),
    ("Rebinding or removing a streaming bubble stops its animation timers", () =>
    {
        var bubble = new ChatBubble { DataContext = new ChatBubbleVM { Role = MessageRole.Assistant, IsStreaming = true, Content = "streaming" } };
        var host = new Window { Content = bubble };
        host.Show();
        Drain();
        Require(GetPrivate(bubble, "_blinkTimer") is not null, "Cursor timer never started.");
        host.Content = null;
        Drain();
        Require(GetPrivate(bubble, "_blinkTimer") is null, "Detached bubble kept a timer alive.");
        host.Content = bubble;
        Drain();
        Require(GetPrivate(bubble, "_blinkTimer") is not null, "Reattached streaming cursor did not resume.");
        bubble.DataContext = new ChatBubbleVM { IsToolActivity = true, ToolSummary = "tool" };
        Drain();
        Require(GetPrivate(bubble, "_blinkTimer") is null, "Tool pill retained the old cursor timer.");
        bubble.DataContext = null;
        Require(!Control<Border>(bubble, "ToolPill").IsVisible, "Cleared binding still displayed the previous tool.");
        host.Close();
    }),
    ("Memory window can add, edit, and delete notes", () =>
    {
        using var f = new Fixture();
        var window = Open(f);
        Require(Control<TextBlock>(window, "EmptyLabel").IsVisible, "Empty state missing.");
        Edit(window, "I prefer short answers.");
        Require(!Control<ListBox>(window, "NotesList").IsEnabled, "Navigation could discard a draft.");
        Click(window, "SaveBtn");
        Require(f.Store.Load().Entries[0].Text == "I prefer short answers.", "UI add failed.");
        Edit(window, "I prefer detailed answers.");
        Click(window, "SaveBtn");
        Require(f.Store.Load().Entries.Count == 1 && f.Store.Load().Entries[0].Text == "I prefer detailed answers.", "UI edit appended or lost a note.");
        Click(window, "DeleteBtn");
        Require(f.Store.Load().Entries.Count == 0 && Control<TextBlock>(window, "EmptyLabel").IsVisible, "UI delete failed.");
        window.Close();
    }),
    ("Discard restores the selected note and re-enables navigation", () =>
    {
        using var f = new Fixture();
        f.Store.Add("original");
        var window = Open(f);
        Select(window, 0);
        Edit(window, "draft changes");
        Click(window, "DiscardBtn");
        Require(Control<TextBox>(window, "NoteText").Text == "original" && Control<ListBox>(window, "NotesList").IsEnabled, "Discard did not restore the editor.");
        Require(f.Store.Load().Entries[0].Text == "original", "Discard wrote changes.");
        window.Close();
    }),
    ("Closing a dirty window keeps the draft until saved or discarded", () =>
    {
        using var f = new Fixture();
        var window = Open(f, "remember this");
        window.Close();
        Drain();
        Require(window.IsVisible && Control<Border>(window, "UnsavedPanel").IsVisible, "Close silently discarded a draft.");
        Click(window, "KeepEditingBtn");
        Require(!Control<Border>(window, "UnsavedPanel").IsVisible, "Keep editing failed.");
        window.Close();
        Click(window, "SaveCloseBtn");
        Require(!window.IsVisible && f.Store.Load().Entries[0].Text == "remember this", "Save and close failed.");
    }),
    ("Remember this saves a full 2,177-character response without shortening it", () =>
    {
        using var f = new Fixture();
        var draft = new string('x', 2_177);
        var window = Open(f, draft);
        Require(Control<TextBox>(window, "NoteText").Text == draft && Control<Button>(window, "SaveBtn").IsEnabled, "Long draft was truncated or rejected.");
        Click(window, "SaveBtn");
        Require(f.Store.Load().Entries[0].Text == draft, "Full response was not saved.");
        window.Close();
    }),
    ("An over-budget draft disables both Save actions and remains available to edit", () =>
    {
        using var f = new Fixture();
        var draft = new string('x', NotesStore.MaxNotesChars + 1);
        var window = Open(f, draft);
        window.Close(); Drain();
        Require(Control<TextBox>(window, "NoteText").Text == draft && !Control<Button>(window, "SaveBtn").IsEnabled
            && !Control<Button>(window, "SaveCloseBtn").IsEnabled, "Over-budget Save and close remained available or lost the draft.");
        Click(window, "KeepEditingBtn");
        Edit(window, "A smaller memory"); Click(window, "SaveBtn"); window.Close();
    }),
    ("A concurrent agent save keeps the user's draft and supports reload then save", () =>
    {
        using var f = new Fixture();
        f.Store.Add("original");
        var window = Open(f);
        Select(window, 0);
        Edit(window, "my edited note");
        new NotesStore(f.Path).Add("agent addition");
        Click(window, "SaveBtn");
        Require(Control<TextBox>(window, "NoteText").Text == "my edited note" && Control<Button>(window, "ReloadBtn").IsEnabled, "Conflict lost the draft or blocked reload.");
        Click(window, "ReloadBtn");
        Require(Control<TextBox>(window, "NoteText").Text == "my edited note", "Reload lost the draft.");
        Click(window, "SaveBtn");
        Require(f.Store.Load().Entries.Select(n => n.Text).SequenceEqual(new[] { "my edited note", "agent addition" }), "Reload/save overwrote the agent note.");
        window.Close();
    }),
    ("Remember action is available only after an assistant reply finishes", () =>
    {
        var vm = new ChatBubbleVM { Role = MessageRole.Assistant, Content = "reply", IsStreaming = true };
        var bubble = new ChatBubble { DataContext = vm };
        Drain();
        Require(!Control<StackPanel>(bubble, "ActionRow").IsVisible && !Control<MenuItem>(bubble, "RememberAssistantMenu").IsEnabled, "Streaming text can be remembered prematurely.");
        vm.IsStreaming = false;
        Drain();
        Require(Control<StackPanel>(bubble, "ActionRow").IsVisible && Control<MenuItem>(bubble, "RememberAssistantMenu").IsEnabled, "Completed reply cannot be remembered.");
    }),
    ("Facts stay hidden without a memory store, and the window can save and forget one", () =>
    {
        using var f = new Fixture();
        f.Store.Add("keep this note");
        var notesOnly = Open(f);
        Require(!Control<Button>(notesOnly, "FactsBtn").IsVisible, "Facts showed up in a notes-only window.");
        Require(!Control<Button>(notesOnly, "ProposalsBtn").IsVisible, "Suggestions showed up in a notes-only window.");
        notesOnly.Close();

        var memory = new MemoryStore(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "ui-facts.db"));
        var window = new NotesWindow(f.Store, null, memory, "Clyde");
        window.Show();
        Drain();
        Require(Control<Button>(window, "FactsBtn").IsVisible, "Facts stayed hidden when a memory store was open.");
        Require(!Control<Button>(window, "ProposalsBtn").IsVisible, "Suggestions showed with nothing waiting.");
        Require(!Control<Border>(window, "ProposalsCard").IsVisible, "The suggestion card showed with nothing waiting.");
        Require(Control<CheckBox>(window, "SoulOnlyChk").IsVisible, "A soul checkbox was missing for the active soul.");
        Edit(window, "an unsaved note");
        Require(!Control<Button>(window, "FactsBtn").IsEnabled, "A dirty note could be left for the facts page.");
        Click(window, "DiscardBtn");
        Click(window, "FactsBtn");
        Require(Control<TextBox>(window, "SubjectBox").Text == "you", "A new fact did not start as you.");
        Control<TextBox>(window, "PropertyBox").Text = "lives in";
        Control<TextBox>(window, "ValueBox").Text = "Gridania";
        Control<TextBox>(window, "SourceBox").Text = "I live in Gridania";
        Drain();
        Click(window, "SaveFactBtn");
        Require(memory.ListFacts().Any(fact => fact.IsCurrent && fact.Value == "Gridania" && fact.Source == "I live in Gridania"),
            "The window did not save the fact in the person's words.");
        Control<ListBox>(window, "FactList").SelectedIndex = 0;
        Drain();
        Click(window, "DeleteFactBtn");
        Require(memory.FactCount == 0, "The window did not forget the fact.");
        memory.Remember("you", "drink", "tea", null, "", false, false);
        memory.Remember("you", "snack", "cake", null, "", false, false);
        Click(window, "BackToNotesBtn");
        Click(window, "FactsBtn");
        Click(window, "ForgetAllFactsBtn");
        Require(Control<TextBlock>(window, "StatusLabel").Text!.Contains("Press Forget all facts again") && memory.FactCount == 2,
            "The first Forget all facts click removed them.");
        Click(window, "ForgetAllFactsBtn");
        Require(memory.FactCount == 0 && f.Store.Load().Entries.Single().Text == "keep this note",
            "Forget all facts removed a note or left a fact.");
        window.Close();
    }),
    ("A waiting suggestion can be accepted or skipped, and a note stays a note", () =>
    {
        using var f = new Fixture();
        f.Store.Add("keep this note");
        var memory = new MemoryStore(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "ui-suggest.db"));
        Require(memory.OfferAll(FactSuggest.FromMessage("I live in Gridania. Call me Blue.")) == 2, "Two sentences were not both offered.");
        var window = new NotesWindow(f.Store, null, memory, "Clyde");
        window.Show();
        Drain();
        var suggestions = Control<Button>(window, "ProposalsBtn");
        Require(suggestions.IsVisible, "A waiting suggestion hid its button.");
        Edit(window, "an unsaved note");
        Require(!suggestions.IsEnabled, "A dirty note could be left for a suggestion.");
        Click(window, "DiscardBtn");
        Click(window, "ProposalsBtn");
        Require(Control<Border>(window, "FactsPanel").IsVisible && Control<Border>(window, "ProposalsCard").IsVisible,
            "Suggestions did not open on the facts page.");
        var list = Control<ListBox>(window, "ProposalList");
        Require(list.Items.Count == 2 && list.SelectedIndex == 0, "The first suggestion was not selected.");
        Require(Control<TextBlock>(window, "ProposalSource").Text == "I live in Gridania", "The person's sentence was not shown.");
        Click(window, "AcceptProposalBtn");
        var saved = memory.ListFacts().Single(fact => fact.IsCurrent);
        Require(saved.Value == "Gridania" && saved.Property == "lives in" && !saved.Pinned && saved.Soul.Length == 0
            && saved.Source == "I live in Gridania" && memory.ListPending().Count == 1,
            "Accept did not save the home, or it saved both.");
        Require(f.Store.Load().Entries.Single().Text == "keep this note", "Accept wrote into the notes.");
        Click(window, "SkipProposalBtn");
        Require(memory.ListPending().Count == 0 && memory.FactCount == 1
            && !memory.ListFacts().Any(fact => fact.Property == "name")
            && !Control<Button>(window, "ProposalsBtn").IsVisible
            && !Control<Border>(window, "ProposalsCard").IsVisible
            && f.Store.Load().Entries.Single().Text == "keep this note",
            "Skip saved a name, left the suggestion up, or changed the note.");
        window.Close();
    }),
    ("Search notes and search facts narrow the lists and leave the rest in place", () =>
    {
        using var f = new Fixture();
        f.Store.Add("House key");
        f.Store.Add("Call me Blue");
        var notesOnly = Open(f);
        var noteSearch = Control<TextBox>(notesOnly, "NoteSearch");
        noteSearch.Text = "house";
        Drain();
        var notes = Control<ListBox>(notesOnly, "NotesList");
        Require(notes.Items.Count == 1 && ((NotesStore.Entry)notes.Items[0]!).Text == "House key",
            "A notes-only window did not narrow to the matching note.");
        noteSearch.Text = "";
        Drain();
        Require(notes.Items.Count == 2, "Clearing the search did not bring the notes back.");
        notesOnly.Close();

        var memory = new MemoryStore(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, "ui-search.db"));
        memory.Remember("you", "lives in", "Gridania", null, "", false, false);
        memory.Remember("you", "drink", "tea", null, "", false, false);
        var window = new NotesWindow(f.Store, null, memory, "Clyde");
        window.Show();
        Drain();
        Click(window, "FactsBtn");
        var factSearch = Control<TextBox>(window, "FactSearch");
        factSearch.Text = "grid";
        Drain();
        var facts = Control<ListBox>(window, "FactList");
        Require(facts.Items.Count == 1 && ((MemoryStore.Fact)facts.Items[0]!).Value == "Gridania",
            "Search facts did not keep the fact whose value starts with the word.");
        factSearch.Text = "";
        Drain();
        Require(facts.Items.Count == 2 && f.Store.Load().Entries.Count == 2, "Clearing fact search dropped a fact or a note.");
        window.Close();
    }),
};
foreach (var (name, run) in uiChecks) RunCheck(name, run);
if (args.Contains("--previews"))
{
    using var f = new Fixture();
    f.Store.Add("I prefer short, plain-English answers.");
    f.Store.Add("My favorite drink is tea.");
    var window = Open(f);
    Select(window, 0);
    SavePreview(window, "memory-panel.png");
    window.Close();
}
if (failures.Count == 0) Console.WriteLine($"All {checks.Count + uiChecks.Length} memory checks passed.");
else
{
    Console.Error.WriteLine($"{failures.Count} memory checks failed.");
    Environment.ExitCode = 1;
}

void RunCheck(string name, Action run)
{
    try
    {
        run();
        Console.WriteLine($"PASS: {name}");
    }
    catch (Exception ex)
    {
        failures.Add(name);
        Console.Error.WriteLine($"FAIL: {name}: {ex.Message}");
    }
}
static object? GetPrivate(object instance, string field) => instance.GetType()
    .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance);
static Process StartAppendProcess(string path, string ready, string start)
{
    var info = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
        RedirectStandardOutput = true, RedirectStandardError = true,
    };
    if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    foreach (var argument in new[] { "--append-fixture", path, ready, start }) info.ArgumentList.Add(argument);
    return Process.Start(info)!;
}
static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}
static T Control<T>(Control parent, string name) where T : Control =>
    parent.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing control: {name}");
static void Drain() => Dispatcher.UIThread.RunJobs();
static void SavePreview(Window window, string name)
{
    var directory = System.IO.Path.Combine(AppContext.BaseDirectory, "previews");
    Directory.CreateDirectory(directory);
    AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
    Drain();
    using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered memory preview.");
    var path = System.IO.Path.Combine(directory, name);
    bitmap.Save(path);
    Console.WriteLine($"Preview: {path}");
}
static void Click(Control window, string name)
{
    var button = Control<Button>(window, name);
    Require(button.IsEnabled, $"{name} should be enabled.");
    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Drain();
}
static void Edit(Control window, string text)
{
    Control<TextBox>(window, "NoteText").Text = text;
    Drain();
}
static void Select(Control window, int index)
{
    Control<ListBox>(window, "NotesList").SelectedIndex = index;
    Drain();
}
static NotesWindow Open(Fixture fixture, string? draft = null)
{
    var window = new NotesWindow(fixture.Store, draft);
    window.Show();
    Drain();
    return window;
}

sealed class Fixture : IDisposable
{
    private readonly string _root = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "fixtures"));
    private readonly string _directory;
    public string Path { get; }
    public NotesStore Store { get; }
    public Fixture()
    {
        _directory = System.IO.Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        Path = System.IO.Path.Combine(_directory, "Notes.md");
        Store = new NotesStore(Path);
    }
    public void Dispose()
    {
        var resolved = System.IO.Path.GetFullPath(_directory);
        if (!resolved.StartsWith(_root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Fixture cleanup escaped the test directory.");
        Directory.Delete(resolved, recursive: true);
    }
}
