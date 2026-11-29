using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InstallerShared;
using Microsoft.Win32;

namespace InstallerBuilder;

/// <summary>Главное окно конструктора установщиков.</summary>
public partial class MainWindow : Window
{
    private const string DefaultInstallPathTemplate = @"C:\Program Files\{AppName}";
    private const string StubFileName = "InstallerStub.exe";

    private bool _isBuilding;
    private string? _lastOutputPath;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public MainWindow()
    {
        InitializeComponent();

        InstallPathBox.Text = DefaultInstallPathTemplate;
        AutoDetectStub();
        Log("Конструктор установщиков запущен.");
    }

    /// <summary>Включает тёмную рамку и заголовок окна (Windows 10 1809+ и Windows 11).</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            int enabled = 1;
            // 20 — современное значение атрибута, 19 — для ранних сборок Windows 10
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
        catch (Exception)
        {
            // Тёмный заголовок — лишь украшение; без него окно работает так же
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isBuilding)
            return;

        e.Cancel = true;
        MessageBox.Show(this, "Идёт сборка установщика. Дождитесь её окончания, затем закройте окно.",
            "Сборка выполняется", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===== Папка с программой и список .exe =====

    private void BrowseSourceButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку с программой" };
        if (Directory.Exists(SourceFolderBox.Text.Trim()))
            dialog.InitialDirectory = SourceFolderBox.Text.Trim();

        if (dialog.ShowDialog(this) != true)
            return;

        SourceFolderBox.Text = dialog.FolderName;
        RefreshExeList(null);
    }

    private void SourceFolderBox_LostFocus(object sender, RoutedEventArgs e) => RefreshExeList(null);

    private void SourceFolderBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            RefreshExeList(null);
    }

    /// <summary>Заполняет выпадающий список всеми .exe из выбранной папки (включая вложенные).</summary>
    private void RefreshExeList(string? preferred)
    {
        string folder = SourceFolderBox.Text.Trim().Trim('"');
        string? current = preferred ?? MainExeCombo.SelectedItem as string;

        MainExeCombo.Items.Clear();
        if (!Directory.Exists(folder))
            return;

        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8
            };

            List<string> executables = Directory.EnumerateFiles(folder, "*.exe", options)
                .Select(path => Path.GetRelativePath(folder, path))
                .OrderBy(relative => relative.Count(c => c == Path.DirectorySeparatorChar))
                .ThenBy(relative => relative, StringComparer.OrdinalIgnoreCase)
                .Take(500)
                .ToList();

            foreach (string relative in executables)
                MainExeCombo.Items.Add(relative);

            if (executables.Count == 0)
            {
                Log("В выбранной папке не найдено ни одного .exe файла.");
                return;
            }

            // Приоритет выбора: сохранённый в профиле → совпадающий с названием папки/программы → первый
            string folderName = new DirectoryInfo(folder).Name;
            string appName = AppNameBox.Text.Trim();

            string? selected =
                FindExecutable(executables, current)
                ?? executables.FirstOrDefault(x => string.Equals(Path.GetFileNameWithoutExtension(x), appName, StringComparison.OrdinalIgnoreCase))
                ?? executables.FirstOrDefault(x => string.Equals(Path.GetFileNameWithoutExtension(x), folderName, StringComparison.OrdinalIgnoreCase))
                ?? executables[0];

            MainExeCombo.SelectedItem = selected;

            if (string.IsNullOrWhiteSpace(AppNameBox.Text))
                AppNameBox.Text = folderName;

            Log($"Найдено .exe файлов: {executables.Count}. Главный: {selected}");
        }
        catch (Exception ex)
        {
            Log("Не удалось просмотреть папку: " + ex.Message);
        }
    }

    private static string? FindExecutable(List<string> executables, string? wanted)
    {
        if (string.IsNullOrWhiteSpace(wanted))
            return null;

        return executables.FirstOrDefault(x => string.Equals(x, wanted.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    // ===== Итоговый файл =====

    private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
    {
        string current = string.IsNullOrWhiteSpace(OutputPathBox.Text) ? "Setup.exe" : OutputPathBox.Text;
        string resolved;
        try
        {
            resolved = PackagerService.ResolveOutputPath(current);
        }
        catch (Exception)
        {
            resolved = Path.Combine(PackagerService.AppDirectory, "Setup.exe");
        }

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить установщик как",
            Filter = "Установщик (*.exe)|*.exe",
            DefaultExt = ".exe",
            AddExtension = true,
            FileName = Path.GetFileName(resolved),
            InitialDirectory = Path.GetDirectoryName(resolved) ?? PackagerService.AppDirectory
        };

        if (dialog.ShowDialog(this) == true)
            OutputPathBox.Text = dialog.FileName;
    }

    // ===== Шаблон InstallerStub.exe =====

    /// <summary>Ищет InstallerStub.exe рядом с InstallerBuilder.exe.</summary>
    private void AutoDetectStub()
    {
        string appDirectory = PackagerService.AppDirectory;
        string[] candidates =
        {
            Path.Combine(appDirectory, StubFileName),
            Path.Combine(appDirectory, "Stub", StubFileName),
            Path.Combine(Environment.CurrentDirectory, StubFileName)
        };

        foreach (string candidate in candidates)
        {
            if (!File.Exists(candidate))
                continue;

            StubPathBox.Text = candidate;
            Log("Найден шаблон установщика: " + candidate);
            return;
        }

        Log($"Файл {StubFileName} рядом с конструктором не найден. Укажите путь к нему вручную.");
        UpdateStubStatus();
    }

    private void BrowseStubButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите InstallerStub.exe",
            Filter = "Шаблон установщика (InstallerStub.exe)|InstallerStub.exe|Исполняемые файлы (*.exe)|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
            StubPathBox.Text = dialog.FileName;
    }

    private void StubPathBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        UpdateStubStatus();

    private void UpdateStubStatus()
    {
        if (StubStatusText == null)
            return;

        string path = StubPathBox.Text.Trim().Trim('"');
        if (path.Length == 0)
        {
            StubStatusText.Text = "Шаблон не выбран. Положите InstallerStub.exe рядом с конструктором или укажите путь вручную.";
            StubStatusText.Foreground = (Brush)FindResource("DangerBrush");
        }
        else if (File.Exists(path))
        {
            StubStatusText.Text = "Шаблон найден.";
            StubStatusText.Foreground = (Brush)FindResource("SuccessBrush");
        }
        else
        {
            StubStatusText.Text = "Файл не найден по указанному пути.";
            StubStatusText.Foreground = (Brush)FindResource("DangerBrush");
        }
    }

    // ===== Профили =====

    private BuildProfile CollectProfile() => new()
    {
        SourceFolder = SourceFolderBox.Text.Trim().Trim('"'),
        MainExecutable = MainExeCombo.SelectedItem as string ?? string.Empty,
        AppName = AppNameBox.Text.Trim(),
        Version = VersionBox.Text.Trim(),
        Publisher = PublisherBox.Text.Trim(),
        DefaultInstallPath = InstallPathBox.Text.Trim(),
        CreateDesktopShortcut = DesktopShortcutCheck.IsChecked == true,
        CreateStartMenuShortcut = StartMenuShortcutCheck.IsChecked == true,
        RunAfterInstall = RunAfterInstallCheck.IsChecked == true,
        OutputPath = OutputPathBox.Text.Trim().Trim('"'),
        StubPath = StubPathBox.Text.Trim().Trim('"')
    };

    private void ApplyProfile(BuildProfile profile)
    {
        SourceFolderBox.Text = profile.SourceFolder;
        AppNameBox.Text = profile.AppName;
        VersionBox.Text = string.IsNullOrWhiteSpace(profile.Version) ? "1.0.0" : profile.Version;
        PublisherBox.Text = profile.Publisher;
        InstallPathBox.Text = string.IsNullOrWhiteSpace(profile.DefaultInstallPath)
            ? DefaultInstallPathTemplate
            : profile.DefaultInstallPath;
        DesktopShortcutCheck.IsChecked = profile.CreateDesktopShortcut;
        StartMenuShortcutCheck.IsChecked = profile.CreateStartMenuShortcut;
        RunAfterInstallCheck.IsChecked = profile.RunAfterInstall;
        OutputPathBox.Text = string.IsNullOrWhiteSpace(profile.OutputPath) ? "Setup.exe" : profile.OutputPath;

        // Путь к шаблону из профиля берём, только если файл на этом компьютере существует;
        // иначе оставляем найденный автоматически
        if (!string.IsNullOrWhiteSpace(profile.StubPath) && File.Exists(profile.StubPath))
            StubPathBox.Text = profile.StubPath;

        RefreshExeList(profile.MainExecutable);
    }

    private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить профиль",
            Filter = "Профиль установщика (*.json)|*.json|Все файлы (*.*)|*.*",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = string.IsNullOrWhiteSpace(AppNameBox.Text)
                ? "profile.json"
                : InstallerFormat.SanitizeFileName(AppNameBox.Text) + ".json"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            string json = JsonSerializer.Serialize(CollectProfile(), InstallerJson.ProfileOptions);
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            Log("Профиль сохранён: " + dialog.FileName);
            SetStatus("Профиль сохранён.", isError: false);
        }
        catch (Exception ex)
        {
            Log("Не удалось сохранить профиль: " + ex.Message);
            SetStatus("Не удалось сохранить профиль: " + ex.Message, isError: true);
        }
    }

    private void LoadProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Загрузить профиль",
            Filter = "Профиль установщика (*.json)|*.json|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            string json = File.ReadAllText(dialog.FileName, Encoding.UTF8);
            BuildProfile? profile = JsonSerializer.Deserialize<BuildProfile>(json, InstallerJson.ProfileOptions);
            if (profile == null)
                throw new InvalidDataException("Файл профиля пуст.");

            ApplyProfile(profile);
            Log("Профиль загружен: " + dialog.FileName);
            SetStatus("Профиль загружен.", isError: false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log("Не удалось загрузить профиль: " + ex.Message);
            SetStatus("Не удалось загрузить профиль: " + ex.Message, isError: true);
        }
    }

    // ===== Сборка =====

    private async void BuildButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBuilding)
            return;

        // Список .exe мог устареть, если папку изменили вручную — обновим, сохранив выбор
        RefreshExeListIfNeeded();

        BuildProfile profile = CollectProfile();
        string? validationError = PackagerService.Validate(profile);
        if (validationError != null)
        {
            Log("Ошибка: " + validationError);
            SetStatus(validationError, isError: true);
            return;
        }

        SetBusy(true);
        BuildProgress.Value = 0;
        ProgressText.Text = "0%";
        SetStatus("Идёт сборка...", isError: false, muted: true);
        Log("=== Начало сборки ===");

        // Progress<T> создан в потоке интерфейса, поэтому обработчики выполняются тоже в нём
        var progress = new Progress<double>(value =>
        {
            BuildProgress.Value = value;
            ProgressText.Text = $"{value:0}%";
        });
        var log = new Progress<string>(Log);

        try
        {
            BuildResult result = await Task.Run(() => PackagerService.Build(profile, progress, log));

            _lastOutputPath = result.OutputPath;
            Log($"Готово! Установщик создан: {result.OutputPath}");
            Log($"Размер: {InstallerFormat.FormatSize(result.OutputSize)}, файлов: {result.FileCount}, " +
                $"время: {result.Elapsed.TotalSeconds:0.0} с");

            BuildProgress.Value = 100;
            ProgressText.Text = "100%";
            SetStatus("Установщик успешно собран: " + result.OutputPath, isError: false);
            OpenFolderButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log("Ошибка сборки: " + ex.Message);
            SetStatus("Ошибка сборки: " + ex.Message, isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RefreshExeListIfNeeded()
    {
        if (MainExeCombo.Items.Count == 0 && Directory.Exists(SourceFolderBox.Text.Trim().Trim('"')))
            RefreshExeList(null);
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastOutputPath == null || !File.Exists(_lastOutputPath))
            return;

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastOutputPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus("Не удалось открыть папку: " + ex.Message, isError: true);
        }
    }

    // ===== Вспомогательное =====

    private void SetBusy(bool busy)
    {
        _isBuilding = busy;
        BuildButton.IsEnabled = !busy;
        LoadProfileButton.IsEnabled = !busy;
        SaveProfileButton.IsEnabled = !busy;
        FormPanel.IsEnabled = !busy;
        if (busy)
            OpenFolderButton.Visibility = Visibility.Collapsed;
    }

    private void SetStatus(string message, bool isError, bool muted = false)
    {
        StatusText.Text = message;
        string brushKey = isError ? "DangerBrush" : muted ? "MutedBrush" : "SuccessBrush";
        StatusText.Foreground = (Brush)FindResource(brushKey);
    }

    private void Log(string message)
    {
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }
}
