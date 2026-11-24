namespace TalkBuddy.Models;

public enum BackendType
{
    Ollama,
    LlamaCpp,
    LLamaSharp,
    /// <summary>The built-in engine: llama.cpp's llama-server, run by TalkBuddy on this computer.</summary>
    BuiltIn
}
