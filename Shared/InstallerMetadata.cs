namespace InstallerShared;

/// <summary>
/// Метаданные установщика. Builder сериализует их в JSON и дописывает в конец Setup.exe,
/// а InstallerStub читает при запуске.
/// </summary>
public sealed class InstallerMetadata
{
    /// <summary>Название программы.</summary>
    public string AppName { get; set; } = string.Empty;

    /// <summary>Версия программы.</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>Издатель (разработчик).</summary>
    public string Publisher { get; set; } = string.Empty;

    /// <summary>
    /// Путь установки по умолчанию. Можно использовать {AppName} и переменные окружения (%ProgramFiles%).
    /// </summary>
    public string DefaultInstallPath { get; set; } = @"C:\Program Files\{AppName}";

    /// <summary>Относительный путь главного .exe внутри установленной папки.</summary>
    public string MainExecutable { get; set; } = string.Empty;

    /// <summary>Значение по умолчанию для чекбокса «Ярлык на Рабочем столе».</summary>
    public bool CreateDesktopShortcut { get; set; } = true;

    /// <summary>Значение по умолчанию для чекбокса «Ярлык в меню Пуск».</summary>
    public bool CreateStartMenuShortcut { get; set; } = true;

    /// <summary>Значение по умолчанию для чекбокса «Запустить программу» на финальном экране.</summary>
    public bool RunAfterInstall { get; set; } = true;

    /// <summary>Суммарный размер файлов после распаковки, байт (для показа требуемого места).</summary>
    public long TotalUncompressedSize { get; set; }

    /// <summary>Количество файлов в архиве.</summary>
    public int FileCount { get; set; }
}
