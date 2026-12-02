using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;

namespace Proteus.Refit.Glb;

/// <summary>
/// Writes POSITION <c>min</c>/<c>max</c> into a finished GLB's JSON chunk. SharpGLTF 1.0.7 computes no bounds for
/// SHORT positions, and glTF requires them on POSITION. Every other JSON value is copied from its original text (an
/// unmodified <see cref="JsonNode"/> writes its raw token), the chunk is re-padded with spaces, and the BIN chunk is
/// copied byte for byte. Anything that isn't the expected GLB throws <see cref="InvalidOperationException"/>, so a
/// half-patched file is never written.
/// </summary>
internal static class GlbBoundsPatch
{
    private const uint Magic = 0x46546C67, Json = 0x4E4F534A, Bin = 0x004E4942;

    /// <summary>The bounds patch, plus <paramref name="extra"/> (the <c>SOLONA_dye</c> extension) applied to the same parse.</summary>
    public static byte[] Apply(byte[] glb, IReadOnlyDictionary<int, (double[] Min, double[] Max)> positionBounds,
                               Action<JsonObject>? extra = null)
    {
        if (glb.Length < 20 || BitConverter.ToUInt32(glb, 0) != Magic || BitConverter.ToUInt32(glb, 4) != 2
            || BitConverter.ToUInt32(glb, 8) != glb.Length)
            throw new InvalidOperationException("not a glTF 2 binary");
        int jsonLength = checked((int)BitConverter.ToUInt32(glb, 12));
        if (BitConverter.ToUInt32(glb, 16) != Json || 20 + jsonLength > glb.Length)
            throw new InvalidOperationException("no JSON chunk");
        int binAt = 20 + jsonLength;
        if (binAt + 8 > glb.Length || BitConverter.ToUInt32(glb, binAt + 4) != Bin)
            throw new InvalidOperationException("no BIN chunk");

        var root = JsonNode.Parse(glb.AsSpan(20, jsonLength).TrimEnd((byte)' ').TrimEnd((byte)0))?.AsObject()
                   ?? throw new InvalidOperationException("empty JSON chunk");
        var accessors = root["accessors"]?.AsArray() ?? throw new InvalidOperationException("no accessors");
        foreach (var (index, (min, max)) in positionBounds)
        {
            if (index < 0 || index >= accessors.Count || accessors[index] is not JsonObject accessor)
                throw new InvalidOperationException($"accessor {index} out of range");
            accessor["min"] = Numbers(min);
            accessor["max"] = Numbers(max);
        }
        extra?.Invoke(root);

        var json = Encoding.UTF8.GetBytes(root.ToJsonString());
        int padded = (json.Length + 3) & ~3;
        var output = new byte[12 + 8 + padded + (glb.Length - binAt)];
        BitConverter.TryWriteBytes(output.AsSpan(0), Magic);
        BitConverter.TryWriteBytes(output.AsSpan(4), 2u);
        BitConverter.TryWriteBytes(output.AsSpan(8), (uint)output.Length);
        BitConverter.TryWriteBytes(output.AsSpan(12), (uint)padded);
        BitConverter.TryWriteBytes(output.AsSpan(16), Json);
        json.CopyTo(output, 20);
        output.AsSpan(20 + json.Length, padded - json.Length).Fill((byte)' ');
        glb.AsSpan(binAt).CopyTo(output.AsSpan(20 + padded));
        return output;
    }

    /// <summary>Whole numbers as integers (the raw bounds of a quantized accessor), others as written.</summary>
    private static JsonArray Numbers(double[] values)
    {
        var array = new JsonArray();
        foreach (var v in values)
            array.Add(v == Math.Floor(v) && Math.Abs(v) < 1e15 ? JsonValue.Create((long)v) : JsonValue.Create(v));
        return array;
    }
}
