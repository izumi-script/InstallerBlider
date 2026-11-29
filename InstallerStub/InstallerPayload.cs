using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Text.Json;
using InstallerShared;
using Microsoft.Win32.SafeHandles;

namespace InstallerStub;

/// <summary>
/// Данные, дописанные Builder-ом в конец exe:
/// [Stub] [ZIP] [JSON] [длина ZIP: 8 байт] [длина JSON: 8 байт] [INST_END].
/// JSON читается в память, а ZIP не копируется: мы отдаём «окно» (SubStream) прямо поверх файла.
/// </summary>
public sealed class InstallerPayload : IDisposable
{
    private const long MaxMetadataSize = 4 * 1024 * 1024;

    private readonly FileStream _file;
    private readonly long _zipOffset;
    private readonly long _zipLength;

    private InstallerPayload(FileStream file, InstallerMetadata metadata, long zipOffset, long zipLength)
    {
        _file = file;
        Metadata = metadata;
        _zipOffset = zipOffset;
        _zipLength = zipLength;
    }

    /// <summary>Метаданные установщика (название, версия, настройки ярлыков и т. д.).</summary>
    public InstallerMetadata Metadata { get; }

    /// <summary>Открывает ZIP-архив как поток только для чтения (с возможностью перемотки).</summary>
    public Stream OpenZip() => new SubStream(_file.SafeFileHandle, _zipOffset, _zipLength);

    /// <summary>
    /// Пытается найти данные установщика в конце файла.
    /// Возвращает null, если сигнатуры нет (это просто шаблон), и бросает исключение, если данные повреждены.
    /// </summary>
    public static InstallerPayload? TryOpen(string exePath)
    {
        // Запущенный exe можно читать, если разрешить совместный доступ
        var file = new FileStream(exePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.None);

        try
        {
            long fileLength = file.Length;
            if (fileLength < InstallerFormat.FooterSize)
            {
                file.Dispose();
                return null;
            }

            SafeFileHandle handle = file.SafeFileHandle;

            // Читаем «хвост» целиком: 8 байт длины ZIP, 8 байт длины JSON, 8 байт сигнатуры
            byte[] footer = new byte[InstallerFormat.FooterSize];
            ReadExactly(handle, fileLength - InstallerFormat.FooterSize, footer);

            if (!footer.AsSpan(16, 8).SequenceEqual(InstallerFormat.MagicBytes))
            {
                file.Dispose();
                return null;
            }

            long zipLength = BinaryPrimitives.ReadInt64LittleEndian(footer.AsSpan(0, 8));
            long jsonLength = BinaryPrimitives.ReadInt64LittleEndian(footer.AsSpan(8, 8));

            if (zipLength <= 0 || jsonLength <= 0 || jsonLength > MaxMetadataSize)
                throw new InvalidDataException("Данные установщика повреждены: некорректные размеры блоков.");

            long jsonOffset = fileLength - InstallerFormat.FooterSize - jsonLength;
            long zipOffset = jsonOffset - zipLength;
            if (jsonOffset < 0 || zipOffset < 0)
                throw new InvalidDataException("Данные установщика повреждены: размеры блоков выходят за границы файла.");

            byte[] jsonBytes = new byte[jsonLength];
            ReadExactly(handle, jsonOffset, jsonBytes);

            InstallerMetadata metadata = JsonSerializer.Deserialize<InstallerMetadata>(jsonBytes, InstallerJson.MetadataOptions)
                ?? throw new InvalidDataException("Метаданные установщика пусты.");

            if (string.IsNullOrWhiteSpace(metadata.AppName))
                throw new InvalidDataException("В метаданных не указано название программы.");

            return new InstallerPayload(file, metadata, zipOffset, zipLength);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Закрывает файл установщика.</summary>
    public void Dispose() => _file.Dispose();

    /// <summary>Читает ровно buffer.Length байт, начиная с абсолютной позиции в файле.</summary>
    private static void ReadExactly(SafeFileHandle handle, long offset, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = RandomAccess.Read(handle, buffer.AsSpan(total), offset + total);
            if (read == 0)
                throw new EndOfStreamException("Неожиданный конец файла установщика.");
            total += read;
        }
    }
}
