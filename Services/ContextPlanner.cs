using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TalkBuddy.Models;

namespace TalkBuddy.Services;

/// <summary>
/// Picks how much conversation memory (context, in tokens) a chat model gets.
/// <para>
/// Automatic asks llama.cpp's fit tool (<c>llama-fit-params</c>, shipped with the built-in engine; it answers
/// in about 2 s without loading the model) how much fits with the whole model still on the graphics card,
/// then keeps the answer between <see cref="Floor"/> and <see cref="Cap"/>. The floor gives thinking models
/// room to finish (4,096 ran out mid-thought); the cap stops an idle chat model holding the whole card, which
/// games and the picture engine need too (people play with TalkBuddy open). The cap was 16,384 until 2026-12-10;
/// measured then on a quiet card, 32,768 cost Qwable 9B 0.5 GB more and Gemma 4 12B 0.3 GB, and replies 32k deep
/// were only 7 to 13% slower, so the user chose twice the memory. Measured on a 12 GB RTX 5070 (2026-11-25): Gemma 4 12B fits
/// 118,016, Qwable 9B its full 262,144, and a 27B bigger than the card only the minimum. Left to choose by
/// itself, llama-server keeps the model's full context even for a model bigger than the card and pushes
/// more of the model off the card instead, which is slower.
/// </para>
/// </summary>
public static class ContextPlanner
{
    public const int Floor = 8192;
    public const int Cap = 32768;

    /// <summary>The most the fallback guesses without the fit tool, which is what counts the cache's real size.</summary>
    public const int GuessCap = 16384;

    /// <summary>Why the last choice was made, in plain words (for the engine log).</summary>
    public static string LastReason { get; private set; } = "";

    /// <summary>
    /// The context for <paramref name="modelPath"/>. <paramref name="cacheArgs"/> are the engine's KV-cache
    /// options (e.g. <c>-ctk q8_0 -ctv q8_0</c>), so the estimate matches what will run.
    /// </summary>
    public static async Task<int> ChooseAsync(AppSettings settings, string modelPath, IEnumerable<string>? cacheArgs = null,
        CancellationToken ct = default)
    {
        if (!settings.ContextAuto)
        {
            LastReason = "set by hand in Settings";
            return Math.Max(512, (int)settings.ContextSize);
        }
        return await AutomaticAsync(modelPath, cacheArgs, ct);
    }

    /// <summary>The automatic choice, ignoring the Settings switch (the built-in engine calls this itself).</summary>
    public static async Task<int> AutomaticAsync(string modelPath, IEnumerable<string>? cacheArgs = null, CancellationToken ct = default)
    {
        int trained = 0;
        try { trained = GgufReader.Read(modelPath)?.ContextLength ?? 0; } catch { }

        int chosen;
        var fits = await FitOnCardAsync(modelPath, cacheArgs, ct);
        if (fits is int f)
        {
            chosen = Math.Clamp(f, Floor, Cap);
            LastReason = f >= Cap ? $"automatic: {f:N0} fit on the graphics card, capped at {Cap:N0}"
                       : f > Floor ? $"automatic: {f:N0} fit on the graphics card"
                       : $"automatic: the model fills the card, so the minimum of {Floor:N0}";
        }
        else
        {
            chosen = Fallback(modelPath);
            LastReason = $"automatic estimate from the model's size ({chosen:N0})";
        }
        if (trained > 0 && trained < chosen)
        {
            chosen = Math.Max(trained, 2048);
            LastReason += $"; the model itself only knows {trained:N0}";
        }
        return chosen;
    }

    /// <summary>
    /// Without the fit tool: <see cref="GuessCap"/> when the model sits comfortably on the card, otherwise the floor.
    /// A guess from the file size can't tell an older model whose cache is big (Llama 3 8B: 4 GB at 32k) from a
    /// newer one whose cache is small, so it stays at the old cap.
    /// </summary>
    internal static int Fallback(string modelPath)
    {
        try
        {
            long size = ModelFolders.ModelSize(modelPath);
            long vram = GpuInfo.CudaGpus.Select(g => g.VramBytes).DefaultIfEmpty(0).Max();
            if (vram > 0 && size * 1.1 + 1.5 * (1L << 30) < vram) return GuessCap;
        }
        catch { }
        return Floor;
    }

    /// <summary>The fit tool next to the installed built-in engine, or null.</summary>
    public static string? FindFitTool()
    {
        var server = EngineHost.FindServer();
        if (server is null) return null;
        var tool = Path.Combine(Path.GetDirectoryName(server)!, OperatingSystem.IsWindows() ? "llama-fit-params.exe" : "llama-fit-params");
        return File.Exists(tool) ? tool : null;
    }

    private static readonly Regex FittedContext = new(@"(?:^|\s)-c\s+(\d+)", RegexOptions.Compiled);

    /// <summary>The most context that fits with the whole model on the card, or null when it can't be asked.</summary>
    public static async Task<int?> FitOnCardAsync(string modelPath, IEnumerable<string>? cacheArgs, CancellationToken ct)
    {
        var tool = FindFitTool();
        if (tool is null || !File.Exists(modelPath)) return null;
        var psi = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(tool)!,
        };
        foreach (var a in new[] { "-m", modelPath, "-c", "0", "--fit-ctx", Floor.ToString(), "-fa", "auto", "-np", "1" })
            psi.ArgumentList.Add(a);
        foreach (var a in cacheArgs ?? []) psi.ArgumentList.Add(a);
        EngineHost.OnlyOurOptions(psi);
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            EngineHost.JobObject.Adopt(proc);
            var stdout = proc.StandardOutput.ReadToEndAsync(ct);
            var stderr = proc.StandardError.ReadToEndAsync(ct);   // drained so a chatty run can't block
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            try { await proc.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { try { proc.Kill(true); } catch { } return null; }
            await stderr;
            var m = FittedContext.Match(await stdout);
            return proc.ExitCode == 0 && m.Success && int.TryParse(m.Groups[1].Value, out var c) && c > 0 ? c : null;
        }
        catch { return null; }
    }

    /// <summary>The KV-cache options from an engine argument list (what changes memory per token).</summary>
    public static List<string> CacheArgs(IReadOnlyList<string> engineArgs)
    {
        var keep = new List<string>();
        for (int i = 0; i + 1 < engineArgs.Count; i++)
            if (engineArgs[i] is "-ctk" or "-ctv" or "--cache-type-k" or "--cache-type-v")
                keep.AddRange([engineArgs[i], engineArgs[i + 1]]);
        return keep;
    }
}
