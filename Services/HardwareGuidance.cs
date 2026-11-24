using TalkBuddy.Models;

namespace TalkBuddy.Services;

public sealed record HardwareProfile(IReadOnlyList<DiscreteGpu> Gpus, long SystemMemoryBytes)
{
    public static HardwareProfile Detect() => new(GpuInfo.DiscreteGpus.ToArray(), GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
}

public sealed record ModelAdvice(string Summary, string Detail);

public static class HardwareGuidance
{
    public static ModelAdvice ForChatModel(ModelInfo model, HardwareProfile hardware, bool cpuOnly = false)
    {
        if (model.Backend is not (BackendType.LLamaSharp or BackendType.BuiltIn))
            return new("This model runs through a server", "Its speed and memory capacity depend on the computer running Ollama or llama.cpp, which may be a different computer.");
        if (model.SizeBytes <= 0)
            return new("Model size is unknown", "A memory estimate isn't available for this entry. Try a smaller model if it fails to load or replies are very slow.");

        // File size is only a rough guide: context, activations, and other apps need room too.
        double estimated = model.SizeBytes * 1.2 + 512 * 1024 * 1024;
        var supported = hardware.Gpus.Where(gpu => gpu.Vendor == GpuVendor.Nvidia && gpu.VramBytes > 0).ToArray();
        if (!cpuOnly && supported.Any(gpu => gpu.VramBytes >= estimated))
            return new("Should run comfortably on your GPU", "The model file appears to leave some GPU memory free. Longer conversations, larger context settings, and other apps can still need more room.");
        if (!cpuOnly && supported.Length > 1 && supported.Sum(gpu => (double)gpu.VramBytes) >= estimated)
            return new("May fit across your NVIDIA GPUs", "Auto GPU mode can share the model across your GPUs. This is a size estimate; available memory and context settings still matter.");
        if (hardware.SystemMemoryBytes > 0 && estimated > hardware.SystemMemoryBytes * 0.65)
            return new("A smaller model may be a better fit", "This model is large compared with your computer's main memory. It may be slow or fail to load. Close other large apps or choose a smaller model.");
        if (cpuOnly || supported.Length == 0)
            return new("Main-memory mode may be slower", cpuOnly
                ? "CPU mode is selected. This model uses your computer's main memory; replies may take longer than on a supported GPU. This guide cannot measure memory used by other apps."
                : "A supported NVIDIA GPU wasn't detected. The model may use main memory and the CPU, so replies can be slower. This guide cannot measure memory used by other apps.");
        return new("May be slower: some work may move to main memory", "The model may not fit entirely on your GPU. Auto mode can use a mix of GPU and main memory, or fall back to CPU. A smaller model usually responds faster.");
    }
}
