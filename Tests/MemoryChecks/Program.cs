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
