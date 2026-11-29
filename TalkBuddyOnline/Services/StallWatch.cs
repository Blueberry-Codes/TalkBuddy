using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TalkBuddyOnline.Services;

/// <summary>
/// Reads a download, and gives up when nothing at all arrives for a while: a dropped connection otherwise waits
/// forever with the progress bar frozen. Each piece that arrives starts the wait again, so a slow download is fine.
/// Stopping the download (the outer token) still stops it the usual way, as a cancel rather than a stall.
/// </summary>
public sealed class StallWatch : IDisposable
{
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(60);

    private readonly CancellationTokenSource _cts;
    private readonly CancellationToken _outer;
    public TimeSpan Limit { get; }

    public StallWatch(CancellationToken outer, TimeSpan? limit = null)
    {
        _outer = outer;
        Limit = limit ?? DefaultLimit;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
    }

    /// <summary>A token for waiting on the server's answer (the headers), with the same limit.</summary>
    public CancellationToken Start()
    {
        _cts.CancelAfter(Limit);
        return _cts.Token;
    }

    /// <summary>The next piece of the download; a <see cref="TimeoutException"/> when nothing came within the limit.</summary>
    public async ValueTask<int> ReadAsync(Stream source, Memory<byte> buffer, long soFar)
    {
        _cts.CancelAfter(Limit);
        try { return await source.ReadAsync(buffer, _cts.Token); }
        catch (OperationCanceledException) when (!_outer.IsCancellationRequested)
        {
            throw new TimeoutException($"Nothing arrived for {Limit.TotalSeconds:0} seconds, after {soFar / 1_000_000.0:0.#} MB. The connection may have dropped; try again.");
        }
    }

    /// <summary>Waits for something with the limit (the server's answer); a <see cref="TimeoutException"/> when it doesn't come.</summary>
    public async Task<T> WaitAsync<T>(Func<CancellationToken, Task<T>> work, string what)
    {
        try { return await work(Start()); }
        catch (OperationCanceledException) when (!_outer.IsCancellationRequested)
        {
            throw new TimeoutException($"{what} didn't answer for {Limit.TotalSeconds:0} seconds.");
        }
    }

    public void Dispose() => _cts.Dispose();
}
