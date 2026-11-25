using System;
using TalkBuddy.Helpers;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

/// <summary>What the person chose in the "model didn't load" dialog.</summary>
public enum ModelLoadChoice { Ok, SwitchToCpu, UseEngine }

public partial class ModelLoadErrorDialog : Window
{
    public ModelLoadErrorDialog() : this(new Exception(""), "", "Auto") { }

    public ModelLoadErrorDialog(Exception ex, string filename, string currentGpuMode,
        bool classicEngine = false, string? architecture = null, bool engineAvailable = false)
    {
        InitializeComponent();

        var (heading, cause, suggestion, offerCpu) = Classify(ex, filename, currentGpuMode);
        bool newerKind = false;
        // A file whose header reads fine is a real GGUF: when the classic engine still can't load it,
        // it's a model family that engine doesn't know yet, not a broken file.
        if (classicEngine && !string.IsNullOrWhiteSpace(architecture) && LooksLikeLoadFailure(ex))
        {
            newerKind = true;
            heading = "The classic engine can't run this model";
            cause = $"\"{filename}\" is a valid {architecture} model file, but it uses features newer than the classic engine supports.";
            suggestion = engineAvailable
                ? "The built-in engine runs it. Choose Use the built-in engine below to switch and load it now."
                : "The built-in engine runs newer models like this one. The online helper can install it (Get started).";
            offerCpu = false;
        }
        HeadingLabel.Text    = heading;
        CauseLabel.Text      = cause;
        SuggestionLabel.Text = suggestion;
        TechnicalLabel.Text  = ex.Message
            + (ex.InnerException != null ? $"\n\n{ex.InnerException.Message}" : "");
        SwitchCpuBtn.IsVisible = offerCpu;
        UseEngineBtn.IsVisible = newerKind && engineAvailable;
    }

    private static bool LooksLikeLoadFailure(Exception ex)
    {
        var msg = (ex.Message + " " + ex.InnerException?.Message).ToLowerInvariant();
        return ex.GetType().Name.Contains("LoadWeights") || msg.Contains("failed to load model") || msg.Contains("unknown model architecture");
    }

    private static (string heading, string cause, string suggestion, bool offerCpu)
        Classify(Exception ex, string filename, string gpuMode)
    {
        var msg   = (ex.Message + " " + (ex.InnerException?.Message ?? "")).ToLowerInvariant();
        bool onGpu = gpuMode != "CPU";

        if (ex is DllNotFoundException ||
            msg.Contains("cuda") || msg.Contains("cuinit") || msg.Contains("nvml") ||
            msg.Contains("libcuda") || msg.Contains("cudaerror") || msg.Contains("no cuda"))
            return (
                "GPU driver couldn't load this model",
                "Your NVIDIA GPU or CUDA installation isn't compatible with this model.",
                "Click 'Switch to CPU Mode' below, then try loading the model again. " +
                "You can also try updating your NVIDIA drivers. " +
                "CPU mode is slower but works on any computer.",
                onGpu);

        if (ex is OutOfMemoryException ||
            msg.Contains("out of memory") || msg.Contains("bad_alloc") ||
            msg.Contains("enomem") || msg.Contains("allocation failed") ||
            msg.Contains("not enough memory"))
            return (
                "Not enough memory to load this model",
                $"This model is too large for the available memory.",
                "Try a smaller or more compressed model — look for 'Q4' or 'Q2' in the filename. " +
                "Or click 'Switch to CPU Mode' to use regular RAM instead of GPU memory.",
                onGpu);

        if (ex is System.IO.FileNotFoundException ||
            msg.Contains("no such file") || msg.Contains("cannot open") ||
            msg.Contains("access is denied") || msg.Contains("access denied"))
            return (
                "File not found or inaccessible",
                $"TalkBuddy couldn't open \"{filename}\". It may have been moved, deleted, or locked by another program.",
                "Check that the file still exists and isn't open in another application. " +
                "You can re-select it using the model picker.",
                false);

        if (msg.Contains("gguf") || msg.Contains("magic") || msg.Contains("invalid") ||
            msg.Contains("corrupt") || msg.Contains("format") || msg.Contains("unsupported version"))
            return (
                "File is not a valid model",
                $"\"{filename}\" doesn't appear to be a valid GGUF model, or it may be incomplete.",
                "Make sure the file downloaded completely (check the file size). " +
                "Only GGUF format (.gguf) files are supported — other formats like .safetensors won't work here.",
                false);

        return (
            "Model failed to load",
            "Something unexpected went wrong while loading this model.",
            "Try loading the model again. If it keeps failing, try a different model or " +
            "click 'Switch to CPU Mode' to rule out a GPU issue. " +
            "You can find more detail in the Technical details section below.",
            onGpu);
    }

    private void SwitchCpuBtn_Click(object? sender, RoutedEventArgs e) => Close(ModelLoadChoice.SwitchToCpu);
    private void UseEngineBtn_Click(object? sender, RoutedEventArgs e) => Close(ModelLoadChoice.UseEngine);
    private void OkBtn_Click(object? sender, RoutedEventArgs e) => Close(ModelLoadChoice.Ok);
}
