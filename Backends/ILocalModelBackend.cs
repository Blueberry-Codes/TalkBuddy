namespace TalkBuddy.Backends;

/// <summary>
/// A backend that runs a model file from this computer and has to load it first: LLamaSharp
/// (in-process) and the built-in engine (llama-server, started and owned by TalkBuddy).
/// The chat window, auto-load and Image Studio's VRAM handoff use this instead of a concrete type,
/// so both behave the same way: pick a model, it loads; Pictures can unload it and reload it after.
/// </summary>
public interface ILocalModelBackend : ILLMBackend, IDisposable
{
    bool IsModelLoaded { get; }
    Exception? LastLoadException { get; }
    /// <summary>True when the model fell back to the processor because the graphics card couldn't take it.</summary>
    bool CpuFallbackActive { get; }
    event Action<string>? OnLoadStatus;
    /// <summary>0..1 while a model loads, when the backend can tell (the built-in engine can; LLamaSharp can't).</summary>
    event Action<double>? OnLoadProgress;
    Task LoadModelAsync(string ggufPath, CancellationToken ct = default);
    void UnloadModel();
}
