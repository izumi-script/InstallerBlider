using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO.Compression;

namespace InstallerStub;

/// <summary>Состояние распаковки: процент (0–100) и имя текущего файла.</summary>
public readonly record struct InstallProgress(double Percent, string CurrentFile);

/// <summary>
/// Журнал созданных файлов и папок. Нужен для отката: если установка прервана или упала,
/// удаляем только то, что создали сами (уже существовавшие файлы не удаляются).
/// </summary>
public sealed class ExtractionJournal
{
    public List<string> CreatedFiles { get; } = new();
    public List<string> CreatedDirectories { get; } = new();

    /// <summary>Удаляет созданные файлы, затем пустые созданные папки (от вложенных к верхним).</summary>
    public void Rollback()
    {
        foreach (string file in CreatedFiles)
        {
            try { File.Delete(file); }
            catch { /* файл занят или уже удалён — откат best-effort */ }
        }

        foreach (string directory in Enumerable.Reverse(CreatedDirectories))
        {
            try
            {
                if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
            }
            catch { /* папка занята — пропускаем */ }
        }

        CreatedFiles.Clear();
        CreatedDirectories.Clear();
    }
}

/// <summary>Распаковка ZIP из полезной нагрузки в папку установки.</summary>
public static class InstallerEngine
{
    private const int BufferSize = 128 * 1024;

    /// <summary>
    /// Распаковывает все файлы в целевую папку. Вызывается из фонового потока.
    /// Бросает UnauthorizedAccessException, если нет прав на запись, и OperationCanceledException при отмене.
    /// </summary>
    public static void Install(
        InstallerPayload payload,
        string targetDirectory,
        ExtractionJournal journal,
        IProgress<InstallProgress> progress,
        CancellationToken token)
    {
        string root = Path.GetFullPath(targetDirectory);
        string rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        EnsureDirectory(root, journal);
        VerifyWriteAccess(root);

        using var zip = new ZipArchive(payload.OpenZip(), ZipArchiveMode.Read, leaveOpen: false);

        long totalBytes = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (!IsDirectoryEntry(entry))
                totalBytes += entry.Length;
        }

        long safeTotal = Math.Max(totalBytes, 1);
        long doneBytes = 0;
        var clock = Stopwatch.StartNew();
        long lastReportMs = -1000;
        byte[] buffer = new byte[BufferSize];

        progress.Report(new InstallProgress(0, string.Empty));

        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();

            string relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrEmpty(relativePath))
                continue;

            // Защита от Zip Slip: итоговый путь обязан лежать внутри папки установки
            string destination = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!destination.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Недопустимый путь в архиве: {entry.FullName}");

            if (IsDirectoryEntry(entry))
            {
                EnsureDirectory(destination, journal);
                continue;
            }

            string? parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
                EnsureDirectory(parent, journal);

            bool existedBefore = File.Exists(destination);

            using (Stream input = entry.Open())
            using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write,
                       FileShare.None, BufferSize, FileOptions.SequentialScan))
            {
                // Новый файл фиксируем сразу после создания — для отката
                if (!existedBefore)
                    journal.CreatedFiles.Add(destination);

                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    doneBytes += read;

                    if (clock.ElapsedMilliseconds - lastReportMs >= 40)
                    {
                        lastReportMs = clock.ElapsedMilliseconds;
                        progress.Report(new InstallProgress(doneBytes * 100.0 / safeTotal, relativePath));
                    }
                }
            }

            try
            {
                File.SetLastWriteTime(destination, entry.LastWriteTime.LocalDateTime);
            }
            catch
            {
                // Дата изменения не критична
            }

            progress.Report(new InstallProgress(doneBytes * 100.0 / safeTotal, relativePath));
        }

        progress.Report(new InstallProgress(100, string.Empty));
    }

    /// <summary>В ZIP записи-папки заканчиваются на «/».</summary>
    private static bool IsDirectoryEntry(ZipArchiveEntry entry) =>
        entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');

    /// <summary>Создаёт папку (и недостающих родителей), записывая созданные в журнал.</summary>
    private static void EnsureDirectory(string path, ExtractionJournal journal)
    {
        if (Directory.Exists(path))
            return;

        var missing = new Stack<string>();
        string? current = path.TrimEnd(Path.DirectorySeparatorChar);
        while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
        {
            missing.Push(current);
            current = Path.GetDirectoryName(current);
        }

        while (missing.Count > 0)
        {
            string directory = missing.Pop();
            Directory.CreateDirectory(directory);
            journal.CreatedDirectories.Add(directory);
        }
    }

    /// <summary>Проверяет возможность записи: создаёт и удаляет временный файл.</summary>
    private static void VerifyWriteAccess(string directory)
    {
        string probe = Path.Combine(directory, $".write_test_{Guid.NewGuid():N}.tmp");
        using (File.Create(probe))
        {
        }

        File.Delete(probe);
    }
}
