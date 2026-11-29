using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using InstallerShared;

namespace InstallerBuilder;

/// <summary>Итог сборки установщика.</summary>
public sealed record BuildResult(
    string OutputPath,
    long OutputSize,
    int FileCount,
    long SourceBytes,
    long ZipBytes,
    TimeSpan Elapsed);

/// <summary>
/// Сборка Setup.exe: [InstallerStub.exe] + [ZIP] + [JSON] + [длина ZIP: 8 байт] + [длина JSON: 8 байт] + [INST_END].
/// ZIP пишется во временный файл (удаляется автоматически), поэтому большие программы не занимают память.
/// </summary>
public static class PackagerService
{
    /// <summary>Доля прогресса, отведённая на упаковку; остальное — на склейку итогового файла.</summary>
    private const double PackingShare = 85.0;

    private const int BufferSize = 128 * 1024;

    /// <summary>Уже сжатые форматы: повторное сжатие только тратит время.</summary>
    private static readonly HashSet<string> AlreadyCompressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".bz2", ".xz", ".zst", ".cab", ".jar", ".apk",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".mp3", ".mp4", ".mkv", ".avi", ".mov",
        ".ogg", ".flac", ".aac", ".webm", ".pdf", ".docx", ".xlsx", ".pptx", ".woff2"
    };

    private readonly record struct PackedFile(string FullPath, string EntryName, long Size);

    /// <summary>Папка, где лежит InstallerBuilder.exe.</summary>
    public static string AppDirectory =>
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    /// <summary>Превращает путь из формы в полный: относительный путь отсчитывается от папки Builder-а.</summary>
    public static string ResolveOutputPath(string path)
    {
        string trimmed = path.Trim().Trim('"');
        if (!Path.IsPathRooted(trimmed))
            trimmed = Path.Combine(AppDirectory, trimmed);
        return Path.GetFullPath(trimmed);
    }

    /// <summary>Проверяет настройки перед сборкой. Возвращает текст ошибки или null, если всё в порядке.</summary>
    public static string? Validate(BuildProfile profile)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(profile.SourceFolder) || !Directory.Exists(profile.SourceFolder.Trim()))
                return "Укажите существующую папку с программой.";

            string source = Path.GetFullPath(profile.SourceFolder.Trim());

            if (string.IsNullOrWhiteSpace(profile.MainExecutable))
                return "Выберите главный .exe файл программы.";

            string mainExe = Path.GetFullPath(Path.Combine(source, profile.MainExecutable.Trim()));
            if (!IsInside(source, mainExe))
                return "Главный .exe должен находиться внутри папки с программой.";
            if (!File.Exists(mainExe))
                return "Главный .exe файл не найден в выбранной папке.";

            if (string.IsNullOrWhiteSpace(profile.AppName))
                return "Введите название программы.";
            if (string.IsNullOrWhiteSpace(profile.Version))
                return "Введите версию программы.";
            if (string.IsNullOrWhiteSpace(profile.DefaultInstallPath))
                return "Укажите путь установки по умолчанию.";

            if (string.IsNullOrWhiteSpace(profile.OutputPath))
                return "Укажите путь для сохранения итогового установщика.";
            string output = ResolveOutputPath(profile.OutputPath);
            if (!output.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return "Итоговый установщик должен иметь расширение .exe.";

            if (string.IsNullOrWhiteSpace(profile.StubPath))
                return "Укажите путь к InstallerStub.exe.";
            string stub = Path.GetFullPath(profile.StubPath.Trim().Trim('"'));
            if (string.Equals(stub, output, StringComparison.OrdinalIgnoreCase))
                return "Итоговый установщик не может совпадать с файлом шаблона.";

            return CheckStub(stub);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "Один из путей содержит недопустимые символы или слишком длинный.";
        }
    }

    /// <summary>
    /// Собирает установщик. Выполняется в фоновом потоке; прогресс (0–100) и сообщения журнала
    /// передаются через IProgress. При ошибке бросает исключение с понятным текстом.
    /// </summary>
    public static BuildResult Build(BuildProfile profile, IProgress<double> progress, IProgress<string> log)
    {
        var clock = Stopwatch.StartNew();

        string source = Path.GetFullPath(profile.SourceFolder.Trim());
        string stubPath = Path.GetFullPath(profile.StubPath.Trim().Trim('"'));
        string outputPath = ResolveOutputPath(profile.OutputPath);
        string tempOutputPath = outputPath + ".tmp";

        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
            Directory.CreateDirectory(outputDirectory);

        long lastReportMs = -1000;
        void Report(double percent, bool force = false)
        {
            if (!force && clock.ElapsedMilliseconds - lastReportMs < 50)
                return;
            lastReportMs = clock.ElapsedMilliseconds;
            progress.Report(Math.Min(100.0, percent));
        }

        log.Report("Шаблон установщика: " + stubPath);
        log.Report("Сканирование папки: " + source);
        Report(0, force: true);

        // 1. Список файлов и пустых папок
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = 0 // включаем и скрытые, и системные файлы
        };

        var files = new List<PackedFile>();
        long totalBytes = 0;
        foreach (string path in Directory.EnumerateFiles(source, "*", enumeration))
        {
            // Сам результат сборки (если он лежит внутри исходной папки) в архив не попадает
            if (PathsEqual(path, outputPath) || PathsEqual(path, tempOutputPath))
                continue;

            long size = new FileInfo(path).Length;
            files.Add(new PackedFile(path, Path.GetRelativePath(source, path).Replace('\\', '/'), size));
            totalBytes += size;
        }

        if (files.Count == 0)
            throw new InvalidOperationException("В выбранной папке нет файлов для упаковки.");

        var emptyDirectories = new List<string>();
        foreach (string directory in Directory.EnumerateDirectories(source, "*", enumeration))
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
                emptyDirectories.Add(Path.GetRelativePath(source, directory).Replace('\\', '/') + "/");
        }

        log.Report($"Найдено файлов: {files.Count}, общий размер: {InstallerFormat.FormatSize(totalBytes)}");

        // 2. Упаковка в ZIP (временный файл удаляется при закрытии потока)
        string tempZipPath = Path.Combine(Path.GetTempPath(), $"installer_{Guid.NewGuid():N}.tmp");
        using var zipStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, BufferSize, FileOptions.DeleteOnClose);

        byte[] buffer = new byte[BufferSize];
        long processed = 0;
        long safeTotal = Math.Max(totalBytes, 1);
        bool verbose = files.Count <= 300;

        log.Report("Упаковка файлов...");
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string directoryEntry in emptyDirectories)
                archive.CreateEntry(directoryEntry);

            for (int i = 0; i < files.Count; i++)
            {
                PackedFile file = files[i];
                if (verbose || i % 50 == 0 || i == files.Count - 1)
                    log.Report($"  [{i + 1}/{files.Count}] {file.EntryName}");

                CompressionLevel level = AlreadyCompressed.Contains(Path.GetExtension(file.FullPath))
                    ? CompressionLevel.NoCompression
                    : CompressionLevel.Optimal;

                ZipArchiveEntry entry = archive.CreateEntry(file.EntryName, level);
                entry.LastWriteTime = ToZipTime(File.GetLastWriteTime(file.FullPath));

                try
                {
                    using var input = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.SequentialScan);
                    using Stream entryStream = entry.Open();

                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        entryStream.Write(buffer, 0, read);
                        processed += read;
                        Report(processed * PackingShare / safeTotal);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Не удалось упаковать файл «{file.EntryName}»: {ex.Message}", ex);
                }
            }
        }

        zipStream.Flush();
        long zipLength = zipStream.Length;
        log.Report($"Архив готов: {InstallerFormat.FormatSize(zipLength)} (исходно {InstallerFormat.FormatSize(totalBytes)})");
        Report(PackingShare, force: true);

        // 3. JSON-метаданные
        var metadata = new InstallerMetadata
        {
            AppName = profile.AppName.Trim(),
            Version = profile.Version.Trim(),
            Publisher = profile.Publisher.Trim(),
            DefaultInstallPath = profile.DefaultInstallPath.Trim(),
            MainExecutable = profile.MainExecutable.Trim(),
            CreateDesktopShortcut = profile.CreateDesktopShortcut,
            CreateStartMenuShortcut = profile.CreateStartMenuShortcut,
            RunAfterInstall = profile.RunAfterInstall,
            TotalUncompressedSize = totalBytes,
            FileCount = files.Count
        };
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(metadata, InstallerJson.MetadataOptions);

        // 4. Склейка: stub + zip + json + длины + сигнатура (сначала во временный файл)
        log.Report("Сборка итогового установщика...");
        long stubLength = new FileInfo(stubPath).Length;
        long assemblyTotal = Math.Max(stubLength + zipLength, 1);
        long assembled = 0;

        void OnAssembled(int bytes)
        {
            assembled += bytes;
            Report(PackingShare + (100.0 - PackingShare) * assembled / assemblyTotal);
        }

        try
        {
            using (var output = new FileStream(tempOutputPath, FileMode.Create, FileAccess.Write,
                       FileShare.None, BufferSize))
            {
                using (var stub = new FileStream(stubPath, FileMode.Open, FileAccess.Read,
                           FileShare.Read, BufferSize, FileOptions.SequentialScan))
                {
                    CopyWithProgress(stub, output, buffer, OnAssembled);
                }

                zipStream.Seek(0, SeekOrigin.Begin);
                CopyWithProgress(zipStream, output, buffer, OnAssembled);

                output.Write(jsonBytes, 0, jsonBytes.Length);

                byte[] footer = new byte[InstallerFormat.FooterSize];
                BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(0, 8), zipLength);
                BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(8, 8), jsonBytes.Length);
                InstallerFormat.MagicBytes.CopyTo(footer, 16);
                output.Write(footer, 0, footer.Length);
                output.Flush(true);
            }

            File.Move(tempOutputPath, outputPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(tempOutputPath); }
            catch { /* временный файл не удалился — не критично */ }
            throw;
        }

        Report(100, force: true);
        clock.Stop();

        long outputSize = new FileInfo(outputPath).Length;
        return new BuildResult(outputPath, outputSize, files.Count, totalBytes, zipLength, clock.Elapsed);
    }

    // ===== Вспомогательные методы =====

    /// <summary>Проверяет, что файл шаблона существует, похож на exe и ещё не содержит данных установщика.</summary>
    private static string? CheckStub(string stubPath)
    {
        if (!File.Exists(stubPath))
            return "Файл шаблона InstallerStub.exe не найден: " + stubPath;

        using var stream = new FileStream(stubPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        if (stream.Length < 1024)
            return "Файл шаблона слишком мал и не похож на InstallerStub.exe.";

        int first = stream.ReadByte();
        int second = stream.ReadByte();
        if (first != 'M' || second != 'Z')
            return "Указанный файл шаблона не является исполняемым файлом Windows.";

        byte[] tail = new byte[InstallerFormat.MagicBytes.Length];
        stream.Seek(-tail.Length, SeekOrigin.End);
        stream.ReadExactly(tail);
        if (tail.AsSpan().SequenceEqual(InstallerFormat.MagicBytes))
            return "Указанный файл уже содержит данные установщика — это готовый Setup.exe, а не чистый шаблон InstallerStub.exe.";

        return null;
    }

    private static void CopyWithProgress(Stream source, Stream destination, byte[] buffer, Action<int> onBytes)
    {
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            destination.Write(buffer, 0, read);
            onBytes(read);
        }
    }

    private static bool IsInside(string root, string path)
    {
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>ZIP хранит даты только в диапазоне 1980–2107.</summary>
    private static DateTimeOffset ToZipTime(DateTime time)
    {
        if (time.Year < 1980)
            time = new DateTime(1980, 1, 1);
        else if (time.Year > 2107)
            time = new DateTime(2107, 12, 31);

        return new DateTimeOffset(time);
    }
}
