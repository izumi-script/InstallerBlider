namespace InstallerBuilder;

/// <summary>
/// Профиль сборки: все настройки формы Builder-а. Сохраняется в .json и загружается обратно,
/// чтобы не вводить параметры заново.
/// </summary>
public sealed class BuildProfile
{
    /// <summary>Папка с файлами программы.</summary>
    public string SourceFolder { get; set; } = string.Empty;

    /// <summary>Главный .exe — путь относительно исходной папки.</summary>
    public string MainExecutable { get; set; } = string.Empty;

    public string AppName { get; set; } = string.Empty;

    public string Version { get; set; } = "1.0.0";

    public string Publisher { get; set; } = string.Empty;

    /// <summary>Путь установки по умолчанию; {AppName} заменяется названием программы.</summary>
    public string DefaultInstallPath { get; set; } = @"C:\Program Files\{AppName}";

    public bool CreateDesktopShortcut { get; set; } = true;

    public bool CreateStartMenuShortcut { get; set; } = true;

    public bool RunAfterInstall { get; set; } = true;

    /// <summary>Куда сохранить итоговый установщик (относительный путь считается от папки Builder-а).</summary>
    public string OutputPath { get; set; } = "Setup.exe";

    /// <summary>Путь к InstallerStub.exe (шаблону установщика).</summary>
    public string StubPath { get; set; } = string.Empty;
}
