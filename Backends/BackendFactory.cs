using TalkBuddy.Models;

namespace TalkBuddy.Backends;

public static class BackendFactory
{
    public static ILLMBackend Create(AppSettings settings) => settings.BackendType switch
    {
        BackendType.LLamaSharp => new LLamaSharpBackend(settings),
        BackendType.Ollama     => new OllamaBackend(settings),
        BackendType.LlamaCpp   => new LlamaCppBackend(settings),
        BackendType.BuiltIn    => new EngineBackend(settings),
        _ => throw new ArgumentOutOfRangeException(nameof(settings.BackendType))
    };
}
