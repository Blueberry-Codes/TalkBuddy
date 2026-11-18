using System.Text;
using TalkBuddy.Services;

// Dependency-free regression checks: no model, GPU, network, or user data required.
var checks = new (string Name, Action Run)[]
{
    ("Empty and unchanged buffers do not publish snapshots", () =>
    {
        var buffer = new StreamingTextBuffer();
        Require(!buffer.TryFlush(out _, out _), "Empty buffer published.");
        buffer.Append("");
        Require(!buffer.TryFlush(out _, out _), "Empty token published.");
        buffer.Append("hello");
        Require(buffer.TryFlush(out var text, out var count) && text == "hello" && count == 1,
            "First token missing.");
        Require(!buffer.TryFlush(out _, out _), "Unchanged content published twice.");
    }),
    ("A fast 10,000-token burst publishes once with the exact text and count", () =>
    {
        var buffer = new StreamingTextBuffer();
        var expected = new StringBuilder();
        for (int i = 0; i < 10_000; i++)
        {
            var token = $"{i},";
            buffer.Append(token);
            expected.Append(token);
        }
        Require(buffer.TryFlush(out var text, out var count), "Burst not published.");
        Require(text == expected.ToString() && count == 10_000, "Burst lost or reordered tokens.");
        Require(!buffer.TryFlush(out _, out _), "Burst published twice.");
    }),
    ("Later batches retain earlier text and cumulative token count", () =>
    {
        var buffer = new StreamingTextBuffer();
        buffer.Append("first");
        buffer.TryFlush(out _, out _);
        buffer.Append(" second");
        buffer.Append(" third");
        Require(buffer.TryFlush(out var text, out var count) && text == "first second third" && count == 3,
            "Later batch overwrote or duplicated earlier text.");
    }),
    ("Completion captures pending text before any timer tick", () =>
    {
        var buffer = new StreamingTextBuffer();
        buffer.Append("a short reply");
        Require(buffer.Complete() == "a short reply", "Short reply lost before first tick.");
        Require(!buffer.TryFlush(out _, out _), "Timer could overwrite completed text.");
    }),
    ("Stop/error snapshot contains both displayed and pending text", () =>
    {
        var buffer = new StreamingTextBuffer();
        buffer.Append("already displayed");
        buffer.TryFlush(out _, out _);
        buffer.Append(" and still pending");
        Require(buffer.Complete() == "already displayed and still pending", "Pending tail was lost.");
        buffer.Append(" late token");
        Require(buffer.Complete() == "already displayed and still pending", "Late token changed terminal text.");
        Require(!buffer.TryFlush(out _, out _), "Late token revived a closed stream.");
    }),
    ("Unicode and whitespace survive token boundaries exactly", () =>
    {
        var buffer = new StreamingTextBuffer();
        var expected = "  Hello 😄\n世界\t e\u0301  ";
        foreach (char c in expected) buffer.Append(c.ToString());
        Require(buffer.Complete() == expected, "Unicode or whitespace changed.");
    }),
    ("Concurrent inference and UI sampling do not lose or tear tokens", () =>
    {
        const int total = 20_000;
        var buffer = new StreamingTextBuffer();
        var producer = Task.Run(() =>
        {
            for (int i = 0; i < total; i++) buffer.Append("xy");
        });
        int lastCount = 0;
        while (!producer.IsCompleted)
        {
            if (buffer.TryFlush(out var text, out var count))
            {
                Require(count >= lastCount && text.Length == count * 2, "Torn snapshot or count.");
                Require(text == string.Concat(Enumerable.Repeat("xy", count)), "Corrupt snapshot.");
                lastCount = count;
            }
            Thread.Yield();
        }
        producer.GetAwaiter().GetResult();
        Require(buffer.Complete() == string.Concat(Enumerable.Repeat("xy", total)), "Concurrent tokens lost.");
    }),
    ("A finished turn cannot contaminate the next turn", () =>
    {
        var oldTurn = new StreamingTextBuffer();
        oldTurn.Append("old");
        oldTurn.Complete();
        var newTurn = new StreamingTextBuffer();
        newTurn.Append("new");
        oldTurn.Append(" stale callback");
        Require(newTurn.Complete() == "new" && oldTurn.Complete() == "old", "Turns shared text.");
    }),
};

foreach (var (name, run) in checks)
{
    run();
    Console.WriteLine($"PASS: {name}");
}
Console.WriteLine($"All {checks.Length} streaming checks passed.");

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
