using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TalkBuddy.Services;

public sealed record GgufMetadata(string Architecture, int BlockCount, int ContextLength, int ExpertCount = 0, int ExpertsUsed = 0,
    bool ThinkingSwitch = false)
{
    /// <summary>A mixture-of-experts model: only a few experts work on each word, so it stays quick in RAM.</summary>
    public bool IsMixtureOfExperts => ExpertCount > 1;

    /// <summary>
    /// True when the model's chat template has a thinking switch (enable_thinking: Qwen3, Qwable, Gemma 4, Kolibri;
    /// reasoning_effort: gpt-oss, Inkling), so it thinks before answering and can be asked not to. Templates that only
    /// mention &lt;think&gt; to tidy old replies (Qwen3 30B Instruct 2507, which never thinks) don't count.
    /// </summary>
    /// <summary>True when the model's chat template knows about tools, so it can be offered one (the painting tool).</summary>
    public bool TemplateHasTools { get; init; }

    /// <summary>The width of the model's word vectors (a vision file must hand pictures over at this width).</summary>
    public int EmbeddingLength { get; init; }

    /// <summary>A vision file (mmproj): the width it hands pictures over at, 0 for anything else.</summary>
    public int ProjectionDim { get; init; }

    /// <summary>True for a vision file (mmproj) that reads pictures.</summary>
    public bool IsVisionProjector { get; init; }

    /// <summary>general.name and general.basename, when the file has them ("qwen35-9b-sft", "qwen35").</summary>
    public string Name { get; init; } = "";
    public string BaseName { get; init; } = "";

    public static bool TemplateHasThinkingSwitch(string? template) =>
        template is not null && (template.Contains("enable_thinking", StringComparison.Ordinal)
                                 || template.Contains("reasoning_effort", StringComparison.Ordinal));
}

/// <summary>
/// Reads GGUF file header metadata without loading model weights.
/// Parses only the KV section (typically &lt; 200 KB), making it safe to call on any GGUF.
/// </summary>
public static class GgufReader
{
    private const uint MagicLE = 0x46554747; // "GGUF" little-endian

    // Read from the UI thread and from background work at once, so it's locked; kept with the file's size and time, so a
    // file replaced under the same name is read again
    private static readonly Dictionary<string, (long Length, DateTime Written, GgufMetadata Meta)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static GgufMetadata? Read(string filePath)
    {
        long length; DateTime written;
        try { var info = new FileInfo(filePath); length = info.Exists ? info.Length : -1; written = info.Exists ? info.LastWriteTimeUtc : default; }
        catch { return null; }
        lock (_cache)
            if (_cache.TryGetValue(filePath, out var hit) && hit.Length == length && hit.Written == written) return hit.Meta;
        var meta = ReadInternal(filePath);
        if (meta != null) lock (_cache) _cache[filePath] = (length, written, meta);
        return meta;
    }

    public static void InvalidateCache(string filePath) { lock (_cache) _cache.Remove(filePath); }

    private static GgufMetadata? ReadInternal(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                                          FileShare.Read, bufferSize: 65536);
            using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

            if (br.ReadUInt32() != MagicLE) return null;
            uint version = br.ReadUInt32();
            if (version < 1 || version > 3) return null;

            ulong nTensors = br.ReadUInt64();
            ulong nKv      = br.ReadUInt64();

            string arch          = "";
            int    blockCount    = 0;
            int    contextLength = 0;
            int    expertCount   = 0;
            int    expertsUsed   = 0;
            bool   thinkingSwitch = false, templateHasTools = false;
            int    embeddingLength = 0, projectionDim = 0;
            bool   hasVisionEncoder = false;
            string generalType = "", name = "", baseName = "";

            // KV metadata comes before tensor data: only reads the header section
            ulong limit = Math.Min(nKv, 4096); // safety cap; real models have < 200 KV pairs
            for (ulong i = 0; i < limit; i++)
            {
                string key       = ReadStr(br);
                uint   valueType = br.ReadUInt32();

                if (key == "general.architecture" && valueType == 8)
                {
                    arch = ReadStr(br);
                }
                else if ((key.EndsWith(".block_count") || key.EndsWith(".n_layer")) && IsIntLike(valueType))
                {
                    blockCount = ClampToInt(ReadAsUint(br, valueType));
                }
                else if (key.EndsWith(".context_length") && IsIntLike(valueType))
                {
                    contextLength = ClampToInt(ReadAsUint(br, valueType));
                }
                else if (key.EndsWith(".expert_count") && IsIntLike(valueType))
                {
                    expertCount = ClampToInt(ReadAsUint(br, valueType));
                }
                else if (key.EndsWith(".expert_used_count") && IsIntLike(valueType))
                {
                    expertsUsed = ClampToInt(ReadAsUint(br, valueType));
                }
                else if (key == "tokenizer.chat_template" && valueType == 8)
                {
                    var template = ReadStr(br);
                    thinkingSwitch = GgufMetadata.TemplateHasThinkingSwitch(template);
                    templateHasTools = template.Contains("tools", StringComparison.Ordinal);
                }
                // The vision encoder's own width is clip.vision.embedding_length; only the language model's counts here
                else if (key.EndsWith(".embedding_length") && !key.StartsWith("clip.") && IsIntLike(valueType))
                {
                    embeddingLength = ClampToInt(ReadAsUint(br, valueType));
                }
                else if (key == "clip.vision.projection_dim" && IsIntLike(valueType))
                {
                    projectionDim = ClampToInt(ReadAsUint(br, valueType));
                }
                else if (key == "clip.has_vision_encoder" && valueType == 7)
                {
                    hasVisionEncoder = br.ReadByte() != 0;
                }
                else if (key is "general.type" or "general.name" or "general.basename" && valueType == 8)
                {
                    var text = ReadStr(br);
                    if (key == "general.type") generalType = text;
                    else if (key == "general.name") name = text;
                    else baseName = text;
                }
                else
                {
                    SkipValue(br, valueType);
                }
            }

            // A picture reader may say 0 blocks (Gemma 4 12B's official one: clip.vision.block_count = 0, 2026-12-10); anything else
            // without blocks isn't a model
            bool visionProjector = hasVisionEncoder && projectionDim > 0 && (generalType == "mmproj" || arch == "clip");
            if (blockCount == 0 && !visionProjector) return null;
            return new GgufMetadata(arch, blockCount, contextLength, expertCount, expertsUsed, thinkingSwitch)
            {
                TemplateHasTools = templateHasTools,
                EmbeddingLength = embeddingLength,
                ProjectionDim = projectionDim,
                IsVisionProjector = visionProjector,
                Name = name,
                BaseName = baseName,
            };
        }
        catch { return null; }
    }

    // ── GGUF value type helpers ───────────────────────────────────────────────

    private static string ReadStr(BinaryReader br)
    {
        ulong len = br.ReadUInt64();
        if (len > 1_048_576) throw new InvalidDataException("String exceeds 1 MB sanity limit");
        return Encoding.UTF8.GetString(br.ReadBytes((int)len));
    }

    private static bool IsIntLike(uint t) => t is 4 or 5 or 10 or 11; // UINT32, INT32, UINT64, INT64

    private static uint ReadAsUint(BinaryReader br, uint t) => t switch
    {
        4  => br.ReadUInt32(),
        5  => (uint)br.ReadInt32(),
        10 => (uint)Math.Min(br.ReadUInt64(), uint.MaxValue),
        11 => (uint)Math.Max(0, Math.Min(br.ReadInt64(), uint.MaxValue)),
        _  => throw new InvalidOperationException($"Not an int-like type: {t}")
    };

    private const int MaxArrayDepth = 8;

    private static int ClampToInt(uint v) => v > int.MaxValue ? int.MaxValue : (int)v;

    private static void SkipValue(BinaryReader br, uint type, int depth = 0)
    {
        if (depth > MaxArrayDepth) throw new InvalidDataException("GGUF arrays nested too deeply");
        switch (type)
        {
            case 0: case 1: case 7: br.ReadByte();   break; // UINT8, INT8, BOOL
            case 2: case 3:         br.ReadUInt16();  break; // UINT16, INT16
            case 4: case 5: case 6: br.ReadUInt32();  break; // UINT32, INT32, FLOAT32
            case 8:                 ReadStr(br);       break; // STRING
            case 9:                 SkipArray(br, depth + 1); break; // ARRAY
            case 10: case 11: case 12: br.ReadUInt64(); break; // UINT64, INT64, FLOAT64
            default: throw new InvalidDataException($"Unknown GGUF value type {type}");
        }
    }

    private static void SkipArray(BinaryReader br, int depth)
    {
        if (depth > MaxArrayDepth) throw new InvalidDataException("GGUF arrays nested too deeply");
        uint  elemType = br.ReadUInt32();
        ulong count    = br.ReadUInt64();
        if (count > 1_000_000) throw new InvalidDataException("Array exceeds 1 M elements sanity limit");
        for (ulong i = 0; i < count; i++)
            SkipValue(br, elemType, depth);
    }
}
