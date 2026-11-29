using System.Buffers.Binary;
using System.Text;

class Unpacker
{
    static readonly byte[] _charTable =
    [
        0xD9, 0x93, 0xC3, 0xB7, 0xA7, 0x9B, 0xC2, 0xAF, 0xDF, 0xE1, 0xA4, 0xE6, 0xDA, 0xF0, 0xF2, 0xFD,
        0xE7, 0xED, 0xEE, 0xA8, 0xF1, 0xD8, 0x8C, 0x94, 0xE5, 0xE3, 0xB0, 0xCB, 0xAA, 0x84, 0xC7, 0x83,
        0x95, 0xDD, 0x9A, 0x85, 0x80, 0x92, 0xFF, 0xFE, 0xF4, 0xAC, 0x99, 0xCD, 0xBB, 0xC9, 0xB3, 0xDC,
        0x9E, 0x88, 0xBF, 0xF9, 0xE9, 0xF8, 0xD0, 0xF7, 0xB4, 0xBD, 0xDB, 0xCF, 0xD3, 0xBA, 0xA5, 0xD2,
        0x8F, 0xD1, 0xB9, 0x89, 0xD7, 0xFC, 0xCE, 0x8D, 0x81, 0xEF, 0xFB, 0xB1, 0xAB, 0xE8, 0xB2, 0xC0,
        0xD4, 0xD6, 0xC1, 0xA1, 0x96, 0xE4, 0xB8, 0xEC, 0xA2, 0xEB, 0x9D, 0xD5, 0xA0, 0x82, 0xBC, 0xB5,
        0x98, 0xDE, 0xE0, 0x8A, 0xC6, 0x87, 0xA6, 0x9F, 0x8E, 0x86, 0xCC, 0xFA, 0xF3, 0x97, 0x9C, 0xC4,
        0xB6, 0x90, 0xBE, 0xA9, 0xAE, 0xEA, 0x8B, 0xC8, 0xE2, 0xAD, 0xC5, 0xA3, 0xCA, 0xF5, 0xF6, 0x91,
        0x24, 0x48, 0x5D, 0x1F, 0x1D, 0x23, 0x69, 0x65, 0x31, 0x43, 0x63, 0x76, 0x16, 0x47, 0x68, 0x40,
        0x71, 0x7F, 0x25, 0x01, 0x17, 0x20, 0x54, 0x6D, 0x60, 0x2A, 0x22, 0x05, 0x6E, 0x5A, 0x30, 0x67,
        0x5C, 0x53, 0x58, 0x7B, 0x0A, 0x3E, 0x66, 0x04, 0x13, 0x73, 0x1C, 0x4C, 0x29, 0x79, 0x74, 0x07,
        0x1A, 0x4B, 0x4E, 0x2E, 0x38, 0x5F, 0x70, 0x03, 0x56, 0x42, 0x3D, 0x2C, 0x5E, 0x39, 0x72, 0x32,
        0x4F, 0x52, 0x06, 0x02, 0x6F, 0x7A, 0x64, 0x1E, 0x77, 0x2D, 0x7C, 0x1B, 0x6A, 0x2B, 0x46, 0x3B,
        0x36, 0x41, 0x3F, 0x3C, 0x50, 0x5B, 0x51, 0x44, 0x15, 0x00, 0x0C, 0x3A, 0x2F, 0x21, 0x61, 0x08,
        0x62, 0x09, 0x78, 0x19, 0x55, 0x18, 0x0B, 0x10, 0x4D, 0x34, 0x75, 0x59, 0x57, 0x11, 0x12, 0x49,
        0x0D, 0x14, 0x0E, 0x6C, 0x28, 0x7D, 0x7E, 0x37, 0x35, 0x33, 0x6B, 0x4A, 0x45, 0x0F, 0x27, 0x26
    ];

    static readonly byte[] _dLen =
    [
        0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03,
        0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03,
        0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04,
        0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04,
        0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04,
        0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05,
        0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05,
        0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05,
        0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05,
        0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06,
        0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06,
        0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06,
        0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07,
        0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07,
        0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07,
        0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08
    ];

    static readonly byte[] _dCode =
    [
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01,
        0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02,
        0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03, 0x03,
        0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05, 0x05,
        0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x06, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07, 0x07,
        0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x08, 0x09, 0x09, 0x09, 0x09, 0x09, 0x09, 0x09, 0x09,
        0x0A, 0x0A, 0x0A, 0x0A, 0x0A, 0x0A, 0x0A, 0x0A, 0x0B, 0x0B, 0x0B, 0x0B, 0x0B, 0x0B, 0x0B, 0x0B,
        0x0C, 0x0C, 0x0C, 0x0C, 0x0D, 0x0D, 0x0D, 0x0D, 0x0E, 0x0E, 0x0E, 0x0E, 0x0F, 0x0F, 0x0F, 0x0F,
        0x10, 0x10, 0x10, 0x10, 0x11, 0x11, 0x11, 0x11, 0x12, 0x12, 0x12, 0x12, 0x13, 0x13, 0x13, 0x13,
        0x14, 0x14, 0x14, 0x14, 0x15, 0x15, 0x15, 0x15, 0x16, 0x16, 0x16, 0x16, 0x17, 0x17, 0x17, 0x17,
        0x18, 0x18, 0x19, 0x19, 0x1A, 0x1A, 0x1B, 0x1B, 0x1C, 0x1C, 0x1D, 0x1D, 0x1E, 0x1E, 0x1F, 0x1F,
        0x20, 0x20, 0x21, 0x21, 0x22, 0x22, 0x23, 0x23, 0x24, 0x24, 0x25, 0x25, 0x26, 0x26, 0x27, 0x27,
        0x28, 0x28, 0x29, 0x29, 0x2A, 0x2A, 0x2B, 0x2B, 0x2C, 0x2C, 0x2D, 0x2D, 0x2E, 0x2E, 0x2F, 0x2F,
        0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E, 0x3F
    ];

    static void Main()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        string gameDir = @"D:\belarus-launcher\bin\Debug";
        string outDir = @"D:\belarus_unpacked\gamedata_full";

        var archives = new List<string>();
        archives.AddRange(Directory.GetFiles(Path.Combine(gameDir, "resources"), "*.zov")
            .OrderBy(f => f.Length).ThenBy(f => f));
        archives.AddRange(Directory.GetFiles(Path.Combine(gameDir, "patches"), "*.zov")
            .OrderBy(f => f.Length).ThenBy(f => f));

        foreach (var archive in archives)
        {
            Console.WriteLine($"Распаковка: {Path.GetFileName(archive)}...");
            UnpackArchive(archive, outDir);
        }

        Console.WriteLine($"Готово! Все файлы собраны в: {outDir}");
    }

    static void UnpackArchive(string archivePath, string outDir)
    {
        using var fs = File.OpenRead(archivePath);
        using var br = new BinaryReader(fs);

        byte[]? fatData = null;

        // Перебираем все чанки и находим тот, в котором лежит реальная таблица файлов (FAT)
        while (fs.Position + 8 <= fs.Length)
        {
            uint rawChunkId = br.ReadUInt32();
            uint chunkSize = br.ReadUInt32();
            bool isCompressed = (rawChunkId & 0x80000000) != 0;

            if (chunkSize == 0 || chunkSize > fs.Length - fs.Position)
            {
                break;
            }

            // Таблица файлов обычно от 100 байт до 20 МБ (пропускаем огромный 1.2 ГБ чанк с данными)
            if (chunkSize > 20 * 1024 * 1024)
            {
                fs.Seek(chunkSize, SeekOrigin.Current);
                continue;
            }

            byte[] raw = br.ReadBytes((int) chunkSize);
            byte[] candidate = isCompressed ? DecompressLzhuf(raw) : raw;

            // Проверяем, похож ли распакованный блок на таблицу файлов (содержит известные папки X-Ray)
            if (candidate.Length > 20)
            {
                string headerPreview = Encoding.ASCII.GetString(candidate, 0, Math.Min(candidate.Length, 512));
                if (headerPreview.Contains("configs\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("scripts\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("textures\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("meshes\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("sounds\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("levels\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("shaders\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("anims\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("ai\\", StringComparison.OrdinalIgnoreCase) ||
                    headerPreview.Contains("spawns\\", StringComparison.OrdinalIgnoreCase))
                {
                    fatData = candidate;
                    break;
                }
            }
        }

        if (fatData == null || fatData.Length == 0)
        {
            Console.WriteLine($"  [!] Таблица файлов не найдена в {Path.GetFileName(archivePath)}");
            return;
        }

        int pos = 0;
        int extractedCount = 0;
        char[] invalidFileChars = Path.GetInvalidFileNameChars();

        while (pos + 2 <= fatData.Length)
        {
            ushort entryLen = BinaryPrimitives.ReadUInt16LittleEndian(fatData.AsSpan(pos));
            pos += 2;

            if (entryLen < 16 || pos + entryLen > fatData.Length)
            {
                break;
            }

            uint sizeReal = BinaryPrimitives.ReadUInt32LittleEndian(fatData.AsSpan(pos));
            uint sizeCompressed = BinaryPrimitives.ReadUInt32LittleEndian(fatData.AsSpan(pos + 4));

            int nameLen = entryLen - 16;
            string relPath = string.Empty;

            if (nameLen > 0)
            {
                string rawName = Encoding.GetEncoding(1251).GetString(fatData, pos + 12, nameLen);
                int nullIndex = rawName.IndexOf('\0');
                relPath = (nullIndex >= 0 ? rawName[..nullIndex] : rawName).Trim();
            }

            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(fatData.AsSpan(pos + entryLen - 4));
            pos += entryLen;

            if (string.IsNullOrWhiteSpace(relPath) || relPath.EndsWith('\\') || (offset == 0 && sizeReal == 0))
            {
                continue;
            }

            // Защита от битых имен: проверяем каждую часть пути на недопустимые символы
            string fileName = Path.GetFileName(relPath);
            if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(invalidFileChars) >= 0 || relPath.Any(c => c < 32))
            {
                continue;
            }

            // Проверяем каждую папку и имя файла в пути на недопустимые символы Windows
            var parts = relPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Any(p => p.IndexOfAny(invalidFileChars) >= 0 || p.Any(c => c < 32)))
            {
                continue;
            }


            string fullOutPath = Path.Combine(outDir, relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullOutPath)!);

            if (sizeReal == 0 || sizeCompressed == 0)
            {
                File.WriteAllBytes(fullOutPath, Array.Empty<byte>());
                extractedCount++;
                continue;
            }

            fs.Seek(offset, SeekOrigin.Begin);
            // Проверяем, что размеры и смещение файла адекватны и не выходят за пределы архива
            if (offset >= fs.Length ||
                sizeCompressed > fs.Length - offset ||
                sizeCompressed > int.MaxValue ||
                sizeReal > int.MaxValue)
            {
                continue;
            }

            byte[] fileRaw = br.ReadBytes((int) sizeCompressed);
            byte[] fileContent = (sizeReal != sizeCompressed) ? DecompressLzhuf(fileRaw) : fileRaw;

            File.WriteAllBytes(fullOutPath, fileContent);
            extractedCount++;
        }

        Console.WriteLine($"  -> Успешно извлечено файлов: {extractedCount}");
    }




    static byte[] DecompressLzhuf(byte[] src)
    {
        if (src is null || src.Length < 4)
            return Array.Empty<byte>();

        const int N = 4096;
        const int F = 60;
        const int THRESHOLD = 2;
        const int N_CHAR = 256 - THRESHOLD + F; // 314
        const int T = N_CHAR * 2 - 1;           // 627
        const int R = T - 1;                    // 626
        // В движке (LzHuf.cpp) MAX_FREQ = 0x4000. С 0x8000 дерево
        // перестраивается позже, чем в архиве, и декодер рассинхронизируется
        // на больших файлах (например, dialogs_jupiter_coop.script).
        const int MAX_FREQ = 0x4000;

        uint outSize = BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(0, 4));
        if (outSize == 0)
            return Array.Empty<byte>();

        byte[] dst = new byte[outSize];
        int srcPos = 4;
        int dstPos = 0;

        uint bitBuf = 0;
        int bitLen = 0;

        int GetBit()
        {
            while (bitLen <= 8)
            {
                uint b = srcPos < src.Length ? src[srcPos++] : 0u;
                bitBuf |= b << (8 - bitLen);
                bitLen += 8;
            }
            int res = (int) ((bitBuf >> 15) & 1);
            bitBuf = (bitBuf << 1) & 0xFFFF;
            bitLen--;
            return res;
        }

        int GetByte()
        {
            while (bitLen <= 8)
            {
                uint b = srcPos < src.Length ? src[srcPos++] : 0u;
                bitBuf |= b << (8 - bitLen);
                bitLen += 8;
            }
            int res = (int) ((bitBuf >> 8) & 0xFF);
            bitBuf = (bitBuf << 8) & 0xFFFF;
            bitLen -= 8;
            return res;
        }

        ushort[] freq = new ushort[T + 1];
        short[] prnt = new short[T + N_CHAR];
        short[] son = new short[T];

        // StartHuff
        for (int i = 0; i < N_CHAR; i++)
        {
            freq[i] = 1;
            son[i] = (short) (i + T);
            prnt[i + T] = (short) i;
        }
        int ii = 0, jj = N_CHAR;
        while (jj <= R)
        {
            freq[jj] = (ushort) (freq[ii] + freq[ii + 1]);
            son[jj] = (short) ii;
            prnt[ii] = prnt[ii + 1] = (short) jj;
            ii += 2;
            jj++;
        }
        freq[T] = 0xFFFF;
        prnt[R] = 0;

        void Reconstruct()
        {
            int j = 0;
            for (int i = 0; i < T; i++)
            {
                if (son[i] >= T)
                {
                    freq[j] = (ushort) ((freq[i] + 1) / 2);
                    son[j] = son[i];
                    j++;
                }
            }
            int i2 = 0;
            for (j = N_CHAR; j < T; j++)
            {
                int k = i2 + 1;
                ushort f = (ushort) (freq[i2] + freq[k]);
                freq[j] = f;
                for (k = j - 1; f < freq[k]; k--) ;
                k++;
                int l = j - k;
                Array.Copy(freq, k, freq, k + 1, l);
                freq[k] = f;
                Array.Copy(son, k, son, k + 1, l);
                son[k] = (short) i2;
                i2 += 2;
            }
            for (int i = 0; i < T; i++)
            {
                int k = son[i];
                if (k >= T)
                    prnt[k] = (short) i;
                else
                    prnt[k] = prnt[k + 1] = (short) i;
            }
        }

        void Update(int c)
        {
            if (freq[R] == MAX_FREQ)
                Reconstruct();

            c = prnt[c + T];
            do
            {
                ushort k = ++freq[c];
                int l = c + 1;
                if (k > freq[l])
                {
                    while (k > freq[l + 1]) l++;
                    freq[c] = freq[l];
                    freq[l] = k;

                    int i = son[c];
                    prnt[i] = (short) l;
                    if (i < T) prnt[i + 1] = (short) l;

                    int j = son[l];
                    son[l] = (short) i;

                    prnt[j] = (short) c;
                    if (j < T) prnt[j + 1] = (short) c;
                    son[c] = (short) j;

                    c = l;
                }
                c = prnt[c];
            } while (c != 0);
        }

        byte[] textBuf = new byte[N + F - 1];
        Array.Fill(textBuf, (byte) 0x20, 0, N - F);
        int r = N - F;

        while (dstPos < outSize)
        {
            int c = son[R];
            while (c < T)
                c = son[c + GetBit()];
            c -= T;
            Update(c);

            if (c < 256)
            {
                byte ch = _charTable[c];
                dst[dstPos++] = ch;
                textBuf[r] = ch;
                r = (r + 1) & (N - 1);
            }
            else
            {
                int idx = GetByte();
                int len = _dLen[idx] - 2;
                int pos = idx;
                while (len-- > 0)
                    pos = (pos << 1) + GetBit();
                int offset = (pos & 0x3F) | (_dCode[idx] << 6);

                int start = r - offset - 1;
                int count = c - 255 + THRESHOLD;
                for (int k = 0; k < count && dstPos < outSize; k++)
                {
                    byte ch = textBuf[(start + k) & (N - 1)];
                    dst[dstPos++] = ch;
                    textBuf[r] = ch;
                    r = (r + 1) & (N - 1);
                }
            }
        }

        return dst;
    }

}
