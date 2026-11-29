using System.Buffers.Binary;
using System.Text;

namespace Belarus.ModBuilder;

/// <summary>
/// Упаковщик .zov по формату движка:
///   chunk 666 — ini-заголовок;
///   chunk 0   — блок данных (сюда указывают абсолютные offset'ы файлов);
///   chunk 1   — дескриптор: [u8 nameLen][name][u16 nextChunkId];
///   chunk next — второй дескриптор: [u8 nameLen][name][u16 entriesChunkId];
///   chunk entries — FAT: [u16 len][u32 real][u32 comp][u32 crc][name CP1251][u32 offset].
/// Файлы пишутся без сжатия (real == comp), чтобы не тащить сюда модифицированный LZHUF.
/// </summary>
public static class ZovPackager
{
    private const uint HeaderChunkId = 666;
    private const uint DataChunkId = 0;
    private const uint DescriptorChunkId = 1;
    private const uint Descriptor2ChunkId = 0x0200;
    private const uint EntriesChunkId = 0x0201;

    // Первые 512 байт блока данных — нули: чтобы эвристика Unpacker'а не приняла данные за FAT.
    private const int DataPadding = 512;

    private const string ArchiveHeader =
        "[header]\r\n" +
        "auto_load = true\r\n" +
        "creator = \"gsc game world\"\r\n" +
        "entry_point = $fs_root$\\gamedata\\\r\n" +
        "level_name = single\r\n" +
        "level_ver = 1.0\r\n" +
        "link = \"www.gsc-game.com\"\r\n";

    private static readonly uint[] _crcTable = BuildCrcTable();

    static ZovPackager()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool TryPack(
        string sourceDir,
        IReadOnlyList<string> relativePaths,
        string outputFile,
        out string error)
    {
        error = string.Empty;
        var tempFile = outputFile + ".tmp";

        try
        {
            var directories = CollectDirectories(relativePaths);
            var files = relativePaths
                .Select(relativePath => (RelativePath: relativePath, FullPath: Path.Combine(sourceDir, relativePath)))
                .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }

            using (var stream = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                WriteChunk(stream, HeaderChunkId, Encoding.UTF8.GetBytes(ArchiveHeader));

                // --- блок данных ---
                WriteU32(stream, DataChunkId);
                var dataSizePosition = stream.Position;
                WriteU32(stream, 0);
                stream.Write(new byte[DataPadding]);

                var entries = new List<FatEntry>(files.Count);
                foreach (var (relativePath, fullPath) in files)
                {
                    var content = File.ReadAllBytes(fullPath);
                    var pointer = checked((uint) stream.Position);
                    var crc = ComputeCrc32(content);

                    stream.Write(content);
                    entries.Add(new FatEntry(relativePath, (uint) content.Length, (uint) content.Length, crc, pointer));
                }

                var dataEnd = stream.Position;
                stream.Position = dataSizePosition;
                WriteU32(stream, checked((uint) (dataEnd - (dataSizePosition + 4))));
                stream.Position = dataEnd;

                // --- дескрипторы и FAT ---
                using var fat = new MemoryStream();
                foreach (var directory in directories)
                {
                    WriteFatEntry(fat, directory, 0, 0, 0, 0);
                }

                foreach (var entry in entries)
                {
                    WriteFatEntry(fat, entry.RelativePath, entry.SizeReal, entry.SizeCompressed, entry.Crc, entry.Pointer);
                }

                WriteChunk(stream, DescriptorChunkId, BuildDescriptor("patch", Descriptor2ChunkId));
                WriteChunk(stream, Descriptor2ChunkId, BuildDescriptor("files", EntriesChunkId));
                WriteChunk(stream, EntriesChunkId, fat.ToArray());
            }

            File.Move(tempFile, outputFile, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            TryDelete(tempFile);
            return false;
        }
    }

    private static List<string> CollectDirectories(IEnumerable<string> relativePaths)
    {
        var directories = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var relativePath in relativePaths)
        {
            var directory = Path.GetDirectoryName(relativePath);
            while (!string.IsNullOrEmpty(directory))
            {
                directories.Add(directory + "\\");
                directory = Path.GetDirectoryName(directory);
            }
        }

        return directories.ToList();
    }

    private static void WriteFatEntry(
        Stream stream,
        string name,
        uint sizeReal,
        uint sizeCompressed,
        uint crc,
        uint pointer)
    {
        var nameBytes = Encoding.GetEncoding(1251).GetBytes(name.ToLowerInvariant());
        WriteU16(stream, checked((ushort) (16 + nameBytes.Length)));
        WriteU32(stream, sizeReal);
        WriteU32(stream, sizeCompressed);
        WriteU32(stream, crc);
        stream.Write(nameBytes);
        WriteU32(stream, pointer);
    }

    private static byte[] BuildDescriptor(string name, uint nextChunkId)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        var descriptor = new byte[1 + nameBytes.Length + sizeof(ushort)];
        descriptor[0] = checked((byte) nameBytes.Length);
        nameBytes.CopyTo(descriptor, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(1 + nameBytes.Length), checked((ushort) nextChunkId));
        return descriptor;
    }

    private static void WriteChunk(Stream stream, uint id, byte[] data)
    {
        WriteU32(stream, id);
        WriteU32(stream, checked((uint) data.Length));
        stream.Write(data);
    }

    private static void WriteU16(Stream stream, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc = _crcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // ignore
        }
    }

    private readonly record struct FatEntry(string RelativePath, uint SizeReal, uint SizeCompressed, uint Crc, uint Pointer);
}
