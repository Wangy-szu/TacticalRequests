using System.IO.Compression;
using System.Security.Cryptography;

namespace TacticalRequests.Core;

public sealed class SlTransfer
{
    public const int ChunkSize = 8192, MaxBytes = 4 * 1024 * 1024, MaxChunks = 128;
    private readonly byte[]?[] chunks;
    public string Hash { get; }
    public SlTransfer(string hash, int count)
    {
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit) || count is < 1 or > MaxChunks) throw new InvalidDataException("Invalid SL transfer");
        Hash = hash; chunks = new byte[count][];
    }
    public bool Add(int index, byte[] data)
    {
        if (index < 0 || index >= chunks.Length || data.Length is < 1 or > ChunkSize) return false;
        if (chunks[index] != null) return chunks[index]!.SequenceEqual(data);
        chunks[index] = data.ToArray(); return true;
    }
    public bool Complete => chunks.All(chunk => chunk != null);
    public byte[] Decode()
    {
        if (!Complete) throw new InvalidDataException("Incomplete SL transfer");
        using var compressed = new MemoryStream(chunks.SelectMany(chunk => chunk!).ToArray());
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var result = new MemoryStream();
        byte[] buffer = new byte[8192]; int count;
        while ((count = gzip.Read(buffer)) > 0)
        { if (result.Length + count > MaxBytes) throw new InvalidDataException("SL save too large"); result.Write(buffer, 0, count); }
        byte[] data = result.ToArray();
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(Hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SL checksum mismatch");
        return data;
    }
    public static (string Hash, byte[][] Chunks) Encode(byte[] data)
    {
        if (data.Length is < 1 or > MaxBytes) throw new InvalidDataException("SL save too large");
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, true)) gzip.Write(data);
        var chunks = stream.ToArray().Chunk(ChunkSize).ToArray();
        if (chunks.Length > MaxChunks) throw new InvalidDataException("Compressed SL save too large");
        return (Convert.ToHexString(SHA256.HashData(data)), chunks);
    }
}
