using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TalkBuddy.Services;

/// <summary>
/// The parts list at the front of a model file: every tensor's name and shape, plus the small text
/// and number metadata (GGUF key/values, the safetensors "__metadata__" block). Read in a moment,
/// without loading any weights. Shapes are always outermost first (PyTorch order); GGUF stores them
/// the other way round and is flipped here, so a conv weight reads [out, in, kh, kw] for both formats.
/// </summary>
public sealed class ModelHeader
{
    public IReadOnlyDictionary<string, long[]> Tensors { get; }
    public IReadOnlyDictionary<string, string> Meta { get; }

    /// <summary>The file this was read from (set by <see cref="Read"/>), for <see cref="Values"/>.</summary>
    public string FilePath { get; private set; } = "";

    /// <summary>Where each tensor's numbers start in the file, and how they're stored (F32, F16, BF16 or other).</summary>
    private readonly Dictionary<string, (long Offset, string Type)> _data;

    private ModelHeader(Dictionary<string, long[]> tensors, Dictionary<string, string> meta,
        Dictionary<string, (long Offset, string Type)>? data = null)
    {
        Tensors = tensors;
        Meta = meta;
        _data = data ?? [];
    }

    /// <summary>
    /// The numbers of a small tensor stored as plain floats (F32, F16 or BF16), read straight from the file; null for a
    /// quantized or large tensor, or when the file can't be read. Used for a model's fingerprint (a few hundred numbers).
    /// </summary>
    public float[]? Values(string name, int largest = 65536)
    {
        if (FilePath.Length == 0 || !Tensors.TryGetValue(name, out var shape) || !_data.TryGetValue(name, out var at)) return null;
        long count = shape.Length == 0 ? 1 : shape.Aggregate(1L, (a, b) => a * b);
        int size = at.Type switch { "F32" => 4, "F16" or "BF16" => 2, _ => 0 };
        if (size == 0 || count <= 0 || count > largest) return null;
        try
        {
            using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            if (at.Offset < 0 || at.Offset + count * size > fs.Length) return null;
            fs.Seek(at.Offset, SeekOrigin.Begin);
            var bytes = new byte[count * size];
            int read = 0;
            while (read < bytes.Length) { int r = fs.Read(bytes, read, bytes.Length - read); if (r <= 0) return null; read += r; }
            var values = new float[count];
            for (int i = 0; i < count; i++)
                values[i] = at.Type switch
                {
                    "F32" => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4)),
                    "F16" => (float)BinaryPrimitives.ReadHalfLittleEndian(bytes.AsSpan(i * 2)),
                    _ => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2)) << 16),
                };
            return values;
        }
        catch { return null; }
    }

    /// <summary>The first tensor whose name ends with one of <paramref name="suffixes"/> (tried in order), or null.</summary>
    public string? NameEndingWith(params string[] suffixes)
    {
        foreach (var suffix in suffixes)
            foreach (var name in Tensors.Keys)
                if (name.EndsWith(suffix, StringComparison.Ordinal)) return name;
        return null;
    }

    /// <summary>The shape of the first tensor whose name ends with <paramref name="suffix"/> (any prefix, e.g. "first_stage_model.").</summary>
    public long[]? ShapeEndingWith(string suffix)
    {
        foreach (var (name, shape) in Tensors)
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && (name.Length == suffix.Length || name[name.Length - suffix.Length - 1] == '.' || suffix[0] == '.'))
                return shape;
        return null;
    }

    /// <summary>True when any tensor name contains <paramref name="fragment"/> (case-insensitive).</summary>
    public bool Has(string fragment) => Tensors.Keys.Any(k => k.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    public string MetaText(string key) => Meta.TryGetValue(key, out var v) ? v : "";

    public long MetaNumber(string key) =>
        Meta.TryGetValue(key, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    // ── Reading, cached per file (re-read when the file changes) ─────────────

    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written, ModelHeader? Header)> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads a .gguf or .safetensors header. Null when the file can't be read or isn't one. Never throws.</summary>
    public static ModelHeader? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            if (_cache.TryGetValue(info.FullName, out var hit) && hit.Length == info.Length && hit.Written == info.LastWriteTimeUtc)
                return hit.Header;
            var header = info.Extension.Equals(".gguf", StringComparison.OrdinalIgnoreCase) ? ReadGguf(info.FullName)
                       : info.Extension.Equals(".safetensors", StringComparison.OrdinalIgnoreCase) || info.Extension.Equals(".sft", StringComparison.OrdinalIgnoreCase)
                           ? ReadSafetensors(info.FullName) : null;
            if (header is not null) header.FilePath = info.FullName;
            _cache[info.FullName] = (info.Length, info.LastWriteTimeUtc, header);
            return header;
        }
        catch { return null; }
    }

    // ── safetensors: an 8-byte length, then a JSON object of name -> {dtype, shape, data_offsets} ──

    private static ModelHeader? ReadSafetensors(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> lenBuf = stackalloc byte[8];
            if (fs.Read(lenBuf) != 8) return null;
            var len = BinaryPrimitives.ReadUInt64LittleEndian(lenBuf);
            if (len < 2 || len > 128UL * 1024 * 1024 || len > (ulong)fs.Length) return null;
            var json = new byte[(int)len];
            int read = 0;
            while (read < json.Length) { int r = fs.Read(json, read, json.Length - read); if (r <= 0) break; read += r; }
            if (read != json.Length) return null;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var tensors = new Dictionary<string, long[]>(StringComparer.Ordinal);
            var meta = new Dictionary<string, string>(StringComparer.Ordinal);
            var data = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
            long dataStart = 8 + (long)len;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name == "__metadata__")
                {
                    if (prop.Value.ValueKind == JsonValueKind.Object)
                        foreach (var m in prop.Value.EnumerateObject())
                            if (m.Value.ValueKind == JsonValueKind.String && m.Value.GetString() is { Length: < 4096 } s)
                                meta[m.Name] = s;
                    continue;
                }
                if (prop.Value.ValueKind != JsonValueKind.Object || !prop.Value.TryGetProperty("shape", out var shape)
                    || shape.ValueKind != JsonValueKind.Array) { tensors[prop.Name] = []; continue; }
                var dims = new List<long>(4);
                foreach (var d in shape.EnumerateArray())
                    dims.Add(d.TryGetInt64(out var v) ? v : 0);
                tensors[prop.Name] = dims.ToArray();
                if (prop.Value.TryGetProperty("data_offsets", out var offsets) && offsets.ValueKind == JsonValueKind.Array
                    && offsets.GetArrayLength() == 2 && offsets[0].TryGetInt64(out var start)
                    && prop.Value.TryGetProperty("dtype", out var dtype) && dtype.ValueKind == JsonValueKind.String)
                    data[prop.Name] = (dataStart + start, dtype.GetString() ?? "");
            }
            return new ModelHeader(tensors, meta, data);
        }
        catch { return null; }
    }

    // ── GGUF: magic, version, counts, key/values, then tensor infos (name, dims, type, offset) ──

    private const uint GgufMagic = 0x46554747;   // "GGUF"
    private const int MaxName = 1 << 16;
    private const int KeepText = 4096;           // longer strings (chat templates...) are skipped, not kept

    private static ModelHeader? ReadGguf(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
            if (fs.Length < 24 || br.ReadUInt32() != GgufMagic) return null;
            var version = br.ReadUInt32();
            if (version is < 2 or > 3) return null;
            var nTensors = br.ReadUInt64();
            var nKv = br.ReadUInt64();
            if (nTensors > 200_000 || nKv > 200_000) return null;

            var meta = new Dictionary<string, string>(StringComparer.Ordinal);
            for (ulong i = 0; i < nKv; i++)
            {
                var key = ReadString(br, MaxName) ?? throw new InvalidDataException();
                var type = br.ReadUInt32();
                var value = ReadValue(br, fs, type, depth: 0);
                if (value is not null) meta[key] = value;
            }

            var tensors = new Dictionary<string, long[]>(StringComparer.Ordinal);
            var where = new List<(string Name, long Offset, string Type)>();
            for (ulong i = 0; i < nTensors; i++)
            {
                var name = ReadString(br, MaxName) ?? throw new InvalidDataException();
                var nDims = br.ReadUInt32();
                if (nDims > 8) throw new InvalidDataException();
                var dims = new long[nDims];
                for (int d = 0; d < nDims; d++) dims[nDims - 1 - d] = (long)br.ReadUInt64();   // GGUF lists innermost first
                var type = br.ReadUInt32();
                var offset = (long)br.ReadUInt64();
                tensors[name] = dims;
                where.Add((name, offset, type switch { 0 => "F32", 1 => "F16", 30 => "BF16", _ => "other" }));
            }
            // The numbers start after the parts list, at the next multiple of the file's alignment (32 unless it says otherwise)
            long align = meta.TryGetValue("general.alignment", out var a) && long.TryParse(a, out var n) && n > 0 ? n : 32;
            long dataStart = (fs.Position + align - 1) / align * align;
            var data = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
            foreach (var (name, offset, type) in where) data[name] = (dataStart + offset, type);
            return new ModelHeader(tensors, meta, data);
        }
        catch { return null; }
    }

    private static string? ReadString(BinaryReader br, long max)
    {
        var len = br.ReadUInt64();
        if (len > (ulong)max) return null;
        return Encoding.UTF8.GetString(br.ReadBytes((int)len));
    }

    /// <summary>Reads one GGUF value, returning it as text when it's short and simple; arrays are skipped.</summary>
    private static string? ReadValue(BinaryReader br, Stream fs, uint type, int depth)
    {
        switch (type)
        {
            case 0: return br.ReadByte().ToString(CultureInfo.InvariantCulture);
            case 1: return br.ReadSByte().ToString(CultureInfo.InvariantCulture);
            case 2: return br.ReadUInt16().ToString(CultureInfo.InvariantCulture);
            case 3: return br.ReadInt16().ToString(CultureInfo.InvariantCulture);
            case 4: return br.ReadUInt32().ToString(CultureInfo.InvariantCulture);
            case 5: return br.ReadInt32().ToString(CultureInfo.InvariantCulture);
            case 6: return br.ReadSingle().ToString(CultureInfo.InvariantCulture);
            case 7: return br.ReadByte() != 0 ? "true" : "false";
            case 10: return br.ReadUInt64().ToString(CultureInfo.InvariantCulture);
            case 11: return br.ReadInt64().ToString(CultureInfo.InvariantCulture);
            case 12: return br.ReadDouble().ToString(CultureInfo.InvariantCulture);
            case 8:
            {
                var len = br.ReadUInt64();
                if (len > (ulong)(fs.Length - fs.Position)) throw new InvalidDataException();
                if (len <= KeepText) return Encoding.UTF8.GetString(br.ReadBytes((int)len));
                fs.Seek((long)len, SeekOrigin.Current);
                return null;
            }
            case 9:
            {
                if (depth > 2) throw new InvalidDataException();
                var elemType = br.ReadUInt32();
                var count = br.ReadUInt64();
                long size = elemType switch { 0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8, _ => 0 };
                if (size > 0)
                {
                    var bytes = checked((long)count * size);
                    if (bytes > fs.Length - fs.Position) throw new InvalidDataException();
                    fs.Seek(bytes, SeekOrigin.Current);
                }
                else if (elemType == 8)
                {
                    // String arrays (tokenizer vocabularies): skip each one by its length
                    for (ulong i = 0; i < count; i++)
                    {
                        var len = br.ReadUInt64();
                        if (len > (ulong)(fs.Length - fs.Position)) throw new InvalidDataException();
                        fs.Seek((long)len, SeekOrigin.Current);
                    }
                }
                else
                {
                    for (ulong i = 0; i < count; i++) ReadValue(br, fs, elemType, depth + 1);
                }
                return null;
            }
            default: throw new InvalidDataException();
        }
    }
}
