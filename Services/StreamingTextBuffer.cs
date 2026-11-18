using System.Text;

namespace TalkBuddy.Services;

/// <summary>
/// Collects inference-thread tokens without posting UI work for each one.
/// The UI samples dirty snapshots and closes the buffer when the turn ends.
/// </summary>
internal sealed class StreamingTextBuffer
{
    private readonly object _gate = new();
    private readonly StringBuilder _text = new();
    private int _tokenCount;
    private bool _dirty;
    private bool _closed;

    public void Append(string token)
    {
        lock (_gate)
        {
            if (_closed || token.Length == 0) return;
            _text.Append(token);
            _tokenCount++;
            _dirty = true;
        }
    }

    public bool TryFlush(out string text, out int tokenCount)
    {
        lock (_gate)
        {
            tokenCount = _tokenCount;
            text = "";
            if (!_dirty || _closed) return false;
            text = _text.ToString();
            _dirty = false;
            return true;
        }
    }

    /// <summary>Includes tokens not yet displayed and rejects any late tokens.</summary>
    public string Complete()
    {
        lock (_gate)
        {
            _closed = true;
            _dirty = false;
            return _text.ToString();
        }
    }
}
