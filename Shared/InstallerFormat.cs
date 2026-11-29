using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace InstallerShared;

/// <summary>
/// Константы и вспомогательные методы формата итогового Setup.exe:
/// [InstallerStub.exe] + [ZIP] + [JSON] + [длина ZIP, 8 байт] + [длина JSON, 8 байт] + [сигнатура "INST_END"].
/// Файл подключается в оба проекта как «связанный» (linked), поэтому формат всегда совпадает.
/// </summary>
public static class InstallerFormat
{
    /// <summary>Магическая сигнатура в самом конце файла (ровно 8 ASCII-символов).</summary>
    public const string MagicSignature = "INST_END";

    /// <summary>Сигнатура в виде байтов.</summary>
    public static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes(MagicSignature);

    /// <summary>Размер «хвоста»: 8 байт длины ZIP + 8 байт длины JSON + 8 байт сигнатуры.</summary>
    public const int FooterSize = 24;

    /// <summary>Приводит размер в байтах к читаемому виду (КБ, МБ, ГБ).</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        double value = Math.Max(bytes, 0);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} {units[0]}" : $"{value:0.##} {units[unit]}";
    }

    /// <summary>Убирает из строки символы, недопустимые в имени файла или папки.</summary>
    public static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string((name ?? string.Empty).Where(c => !invalid.Contains(c)).ToArray())
            .Trim()
            .TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "Application" : cleaned;
    }
}

/// <summary>Настройки JSON: кириллица сохраняется как есть, а не в виде \uXXXX.</summary>
public static class InstallerJson
{
    /// <summary>Компактный JSON для метаданных внутри Setup.exe.</summary>
    public static JsonSerializerOptions MetadataOptions { get; } = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Читаемый JSON с отступами для файлов профиля Builder-а.</summary>
    public static JsonSerializerOptions ProfileOptions { get; } = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };
}
