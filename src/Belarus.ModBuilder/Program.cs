using System.Text;
using System.Text.Json;

using Belarus.ModBuilder;

class ModBuilder
{
    static readonly string UnpackedDir = @"D:\belarus_unpacked\gamedata_full";
    static readonly string GameRootDir = @"D:\belarus-launcher\bin\Debug";
    static readonly string GameDataDir = Path.Combine(GameRootDir, "gamedata");
    static readonly string BaselineFile = @"D:\belarus_unpacked\baseline_hashes.json";
    static readonly string FriendsPackDir = @"D:\belarus_unpacked\for_friends_gamedata";
    static readonly string PatchFile = @"D:\belarus_unpacked\patch.zov";

    static readonly HashSet<string> IgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".vscode",
        ".vs",
        ".git",
        ".svn",
        ".idea",
    };

    static readonly HashSet<string> IgnoredFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "thumbs.db",
        "desktop.ini",
        ".ds_store",
    };

    static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        if (!Directory.Exists(UnpackedDir))
        {
            Console.WriteLine($"[Ошибка] Папка с распакованными файлами не найдена: {UnpackedDir}");
            return;
        }

        // 1. Если это первый запуск — создаем слепок исходных файлов (чтобы отличать ваши правки от оригинала)
        if (!File.Exists(BaselineFile))
        {
            Console.WriteLine("Первый запуск: индексация оригинальных файлов (это займет 10-20 секунд)...");
            var baseline = ScanDirectory(UnpackedDir);
            SaveBaseline(baseline);
            Console.WriteLine($"Готово! Проиндексировано {baseline.Count} файлов.");
            Console.WriteLine("Теперь вы можете менять любые конфиги/скрипты в D:\\belarus_unpacked\\gamedata_full и запускать эту утилиту снова.");
            return;
        }

        // 2. Загружаем эталон и ищем измененные или новые файлы
        var originalFiles = LoadBaseline();
        var currentFiles = ScanDirectory(UnpackedDir);

        var modifiedRelPaths = currentFiles
            .Where(pair =>
                !originalFiles.TryGetValue(pair.Key, out var originalStamp) ||
                originalStamp.LastWriteTicks != pair.Value.LastWriteTicks ||
                originalStamp.Size != pair.Value.Size)
            .Select(pair => pair.Key)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 3. Очищаем старые папки (локальная gamedata и папка для друзей)
        if (Directory.Exists(GameDataDir))
        {
            Directory.Delete(GameDataDir, recursive: true);
        }
        if (Directory.Exists(FriendsPackDir))
        {
            Directory.Delete(FriendsPackDir, recursive: true);
        }

        EnsureFsGameEnabled();

        if (modifiedRelPaths.Count == 0)
        {
            Console.WriteLine("Измененных файлов не найдено. Папка gamedata в игре очищена (запустится чистый мод).");
            Console.WriteLine($"Существующий патч не изменён: {PatchFile}");
            return;
        }

        Console.WriteLine($"Найдено измененных/новых файлов: {modifiedRelPaths.Count}");
        foreach (var relPath in modifiedRelPaths)
        {
            try
            {
                string src = Path.Combine(UnpackedDir, relPath);
                string dstGame = Path.Combine(GameDataDir, relPath);
                string dstFriends = Path.Combine(FriendsPackDir, relPath);

                Directory.CreateDirectory(Path.GetDirectoryName(dstGame)!);
                File.Copy(src, dstGame, overwrite: true);

                // Дублируем в папку для отправки друзьям
                Directory.CreateDirectory(Path.GetDirectoryName(dstFriends)!);
                File.Copy(src, dstFriends, overwrite: true);

                Console.WriteLine($"  [+] {relPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Ошибка] Не удалось скопировать '{relPath}': {ex.Message}");
                Console.WriteLine("baseline_hashes.json не изменён — файлы останутся в следующей сборке.");
                return;
            }
        }

        // 4. Собираем patch.zov из папки с правками (без .vscode и прочих служебных папок)
        if (!ZovPackager.TryPack(FriendsPackDir, modifiedRelPaths, PatchFile, out var packError))
        {
            Console.WriteLine($"[Ошибка] Не удалось собрать {PatchFile}: {packError}");
            Console.WriteLine("baseline_hashes.json не изменён — файлы останутся в следующей сборке.");
            return;
        }

        // 5. По желанию фиксируем текущие размеры/даты в baseline.
        //    Если не фиксировать — следующий запуск пересоберёт тот же полный патч
        //    из всех правок относительно оригинала.
        var updateBaseline = ResolveBaselineUpdate(args);
        if (updateBaseline)
        {
            if (File.Exists(BaselineFile))
            {
                File.Copy(BaselineFile, BaselineFile + ".bak", overwrite: true);
            }

            foreach (var relPath in modifiedRelPaths)
            {
                originalFiles[relPath] = currentFiles[relPath];
            }

            // На всякий случай вычищаем из baseline игнорируемые пути
            foreach (var ignoredPath in originalFiles.Keys.Where(IsIgnoredPath).ToList())
            {
                originalFiles.Remove(ignoredPath);
            }

            SaveBaseline(originalFiles);
            Console.WriteLine("baseline_hashes.json обновлён: эти файлы больше не попадут в следующий патч.");
        }
        else
        {
            Console.WriteLine("baseline_hashes.json НЕ изменён: при следующем запуске пересоберётся тот же патч.");
        }

        Console.WriteLine("\nСборка мода завершена! Можно запускать игру.");
        Console.WriteLine($"Новый патч: {PatchFile} ({new FileInfo(PatchFile).Length} байт)");
        Console.WriteLine($"Папка с правками для проверки: {FriendsPackDir}");
        Console.WriteLine("Примечание: движок применяет патчи по имени (patch_1..patch_7). " +
                          "Если patch.zov перекрывается старыми, назовите его patch_8.zov (или следующим по номеру).");
        Console.WriteLine("Флаги: --update-baseline (-u) зафиксировать правки, --keep-baseline (-k) не трогать baseline.");
    }

    static bool ResolveBaselineUpdate(string[] args)
    {
        var update = args.Any(arg =>
            arg.Equals("--update-baseline", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("-u", StringComparison.OrdinalIgnoreCase));
        var keep = args.Any(arg =>
            arg.Equals("--keep-baseline", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("-k", StringComparison.OrdinalIgnoreCase));

        if (update && keep)
        {
            Console.WriteLine("[Внимание] Указаны и --update-baseline, и --keep-baseline: baseline не будет изменён.");
            return false;
        }

        if (update)
        {
            return true;
        }

        if (keep)
        {
            return false;
        }

        Console.Write("Обновить baseline_hashes.json (зафиксировать текущие файлы)? [y/N]: ");
        var answer = Console.ReadLine()?.Trim();

        return answer is not null &&
               (answer.Equals("y", StringComparison.OrdinalIgnoreCase) ||
                answer.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                answer.Equals("д", StringComparison.OrdinalIgnoreCase) ||
                answer.Equals("да", StringComparison.OrdinalIgnoreCase));
    }

    static Dictionary<string, FileStamp> ScanDirectory(string rootDir)
    {
        var result = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        foreach (var file in Directory.EnumerateFiles(rootDir, "*", options))
        {
            string relPath = Path.GetRelativePath(rootDir, file);
            if (IsIgnoredPath(relPath))
            {
                continue;
            }

            var info = new FileInfo(file);
            result[relPath] = new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks);
        }

        return result;
    }

    static bool IsIgnoredPath(string relativePath)
    {
        var parts = relativePath.Split('\\', '/');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (IgnoredDirectoryNames.Contains(parts[i]))
            {
                return true;
            }
        }

        return IgnoredFileNames.Contains(Path.GetFileName(relativePath));
    }

    static Dictionary<string, FileStamp> LoadBaseline()
    {
        var parsed = JsonSerializer.Deserialize<Dictionary<string, FileStamp>>(File.ReadAllText(BaselineFile))
                     ?? new Dictionary<string, FileStamp>();

        return new Dictionary<string, FileStamp>(parsed, StringComparer.OrdinalIgnoreCase);
    }

    static void SaveBaseline(Dictionary<string, FileStamp> baseline)
    {
        File.WriteAllText(
            BaselineFile,
            JsonSerializer.Serialize(baseline, new JsonSerializerOptions { WriteIndented = true }));
    }

    static void EnsureFsGameEnabled()
    {
        string fsGamePath = Path.Combine(GameRootDir, "fsgame.ltx");
        if (!File.Exists(fsGamePath))
        {
            Console.WriteLine("[Внимание] Файл fsgame.ltx не найден в корне игры.");
            return;
        }

        var lines = File.ReadAllLines(fsGamePath);
        bool changed = false;

        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("$game_data$", StringComparison.OrdinalIgnoreCase))
            {
                // Меняем false| true| или false| false| на true| true|
                if (lines[i].Contains("false", StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = "$game_data$             = true|   true|   $fs_root$|          gamedata\\";
                    changed = true;
                }
                break;
            }
        }

        if (changed)
        {
            File.WriteAllLines(fsGamePath, lines);
            Console.WriteLine("[fsgame.ltx] Включена загрузка распакованной папки gamedata!");
        }
    }

    record FileStamp(long Size, long LastWriteTicks);
}
