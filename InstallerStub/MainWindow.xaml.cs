using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using InstallerShared;
using Microsoft.Win32;

namespace InstallerStub;

/// <summary>Мастер установки: приветствие → настройки → процесс → завершение.</summary>
public partial class MainWindow : Window
{
    private readonly InstallerPayload _payload;
    private readonly InstallerMetadata _meta;

    private CancellationTokenSource? _cts;
    private bool _isInstalling;
    private bool _closeAfterCancel;
    private string _installDirectory = string.Empty;
    private int _page;

    public MainWindow(InstallerPayload payload)
    {
        _payload = payload;
        _meta = payload.Metadata;

        InitializeComponent();
        InitializeUi();
    }

    // ===== Инициализация =====

    private void InitializeUi()
    {
        Title = $"Установка {_meta.AppName}";
        TitleText.Text = $"Установка — {_meta.AppName}";

        WelcomeAppName.Text = _meta.AppName;
        WelcomeVersion.Text = $"Версия {_meta.Version}";
        if (string.IsNullOrWhiteSpace(_meta.Publisher))
        {
            WelcomePublisher.Visibility = Visibility.Collapsed;
        }
        else
        {
            WelcomePublisher.Text = $"Издатель: {_meta.Publisher}";
        }

        WelcomeDescription.Text =
            $"Этот мастер установит «{_meta.AppName}» на ваш компьютер. Нажмите «Далее», чтобы продолжить.";

        InstallPathBox.Text = ResolveDefaultInstallPath();
        DesktopCheck.IsChecked = _meta.CreateDesktopShortcut;
        StartMenuCheck.IsChecked = _meta.CreateStartMenuShortcut;
        RunAfterCheck.Content = $"Запустить «{_meta.AppName}»";
        RunAfterCheck.IsChecked = _meta.RunAfterInstall;

        RequiredSpaceText.Text = InstallerFormat.FormatSize(_meta.TotalUncompressedSize);
        UpdateDiskSpace();
        ShowPage(0);
    }

    /// <summary>Подставляет {AppName} и переменные окружения в путь установки по умолчанию.</summary>
    private string ResolveDefaultInstallPath()
    {
        string template = string.IsNullOrWhiteSpace(_meta.DefaultInstallPath)
            ? @"C:\Program Files\{AppName}"
            : _meta.DefaultInstallPath;

        string path = template.Replace("{AppName}", InstallerFormat.SanitizeFileName(_meta.AppName),
            StringComparison.OrdinalIgnoreCase);
        return Environment.ExpandEnvironmentVariables(path);
    }

    // ===== Навигация по экранам =====

    private void ShowPage(int page)
    {
        _page = page;

        WelcomePanel.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        ProgressPanel.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
        FinishPanel.Visibility = page == 3 ? Visibility.Visible : Visibility.Collapsed;

        BackButton.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = page == 2 ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = page switch
        {
            0 => "Далее",
            1 => "Установить",
            _ => "Готово"
        };

        StepText.Text = $"Шаг {page + 1} из 4";
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_page == 1)
        {
            HideStatus();
            ShowPage(0);
        }
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        switch (_page)
        {
            case 0:
                ShowPage(1);
                break;
            case 1:
                await StartInstallAsync();
                break;
            case 3:
                FinishAndClose();
                break;
        }
    }

    // ===== Окно: заголовок, закрытие =====

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isInstalling)
        {
            // Закрыть окно сразу нельзя: сначала нужно остановить распаковку и откатить файлы
            e.Cancel = true;
            if (_closeAfterCancel)
                return;

            MessageBoxResult answer = MessageBox.Show(this,
                "Установка ещё не завершена. Прервать её и удалить уже скопированные файлы?",
                "Отмена установки", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
            {
                _closeAfterCancel = true;
                _cts?.Cancel();
            }

            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _payload.Dispose();
    }

    // ===== Экран 2: путь и место на диске =====

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку для установки",
            Multiselect = false
        };

        if (TryGetInstallDirectory(out string current, out _))
        {
            string? existing = FindExistingParent(current);
            if (existing != null)
                dialog.InitialDirectory = existing;
        }

        if (dialog.ShowDialog(this) == true)
            InstallPathBox.Text = dialog.FolderName;
    }

    private void InstallPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        HideStatus();
        UpdateDiskSpace();
    }

    private void UpdateDiskSpace()
    {
        if (AvailableSpaceText == null)
            return;

        if (TryGetInstallDirectory(out string directory, out _) && TryGetFreeSpace(directory, out long free))
        {
            AvailableSpaceText.Text = InstallerFormat.FormatSize(free);
            AvailableSpaceText.Foreground = free < _meta.TotalUncompressedSize
                ? (System.Windows.Media.Brush)FindResource("DangerBrush")
                : (System.Windows.Media.Brush)FindResource("TextBrush");
        }
        else
        {
            AvailableSpaceText.Text = "—";
            AvailableSpaceText.Foreground = (System.Windows.Media.Brush)FindResource("TextBrush");
        }
    }

    /// <summary>Разбирает путь из поля ввода: раскрывает %переменные% и проверяет полноту пути.</summary>
    private bool TryGetInstallDirectory(out string directory, out string error)
    {
        directory = string.Empty;
        error = string.Empty;

        string raw = Environment.ExpandEnvironmentVariables(InstallPathBox.Text.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Укажите папку установки.";
            return false;
        }

        if (!Path.IsPathFullyQualified(raw))
        {
            error = @"Укажите полный путь, например C:\Program Files\Моя программа.";
            return false;
        }

        try
        {
            directory = Path.GetFullPath(raw);
        }
        catch (Exception)
        {
            error = "Путь содержит недопустимые символы.";
            return false;
        }

        return true;
    }

    private static bool TryGetFreeSpace(string fullPath, out long freeBytes)
    {
        freeBytes = 0;
        try
        {
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                return false;

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                return false;

            freeBytes = drive.AvailableFreeSpace;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? FindExistingParent(string path)
    {
        string? current = path;
        while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
            current = Path.GetDirectoryName(current);
        return current;
    }

    private void ShowStatus(string message)
    {
        SettingsStatusText.Text = message;
        SettingsStatusText.Visibility = Visibility.Visible;
    }

    private void HideStatus()
    {
        if (SettingsStatusText == null)
            return;

        SettingsStatusText.Text = string.Empty;
        SettingsStatusText.Visibility = Visibility.Collapsed;
    }

    // ===== Установка =====

    private async Task StartInstallAsync()
    {
        HideStatus();

        if (!TryGetInstallDirectory(out string directory, out string error))
        {
            ShowStatus(error);
            return;
        }

        if (TryGetFreeSpace(directory, out long free) && free < _meta.TotalUncompressedSize)
        {
            ShowStatus($"Недостаточно места на диске: требуется {InstallerFormat.FormatSize(_meta.TotalUncompressedSize)}, " +
                       $"доступно {InstallerFormat.FormatSize(free)}. Освободите место или выберите другой диск.");
            return;
        }

        bool desktopShortcut = DesktopCheck.IsChecked == true;
        bool startMenuShortcut = StartMenuCheck.IsChecked == true;

        _installDirectory = directory;
        ResetProgress();
        ShowPage(2);

        _isInstalling = true;
        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        var journal = new ExtractionJournal();
        var progress = new Progress<InstallProgress>(OnInstallProgress);

        try
        {
            await Task.Run(() => InstallerEngine.Install(_payload, directory, journal, progress, token));

            // Ярлыки создаём в потоке интерфейса (STA) — COM оболочки этого требует
            List<string> warnings = CreateShortcuts(directory, desktopShortcut, startMenuShortcut);

            _isInstalling = false;
            ShowFinishPage(warnings);
        }
        catch (OperationCanceledException)
        {
            await HandleFailureAsync(journal, "Установка отменена. Скопированные файлы удалены.");
        }
        catch (UnauthorizedAccessException)
        {
            await HandleFailureAsync(journal,
                "Нет прав на запись в выбранную папку. Выберите другую папку или запустите установщик от имени администратора.");
        }
        catch (Exception ex)
        {
            await HandleFailureAsync(journal, "Не удалось установить программу: " + ex.Message);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>Откатывает созданные файлы и возвращает пользователя на экран настроек.</summary>
    private async Task HandleFailureAsync(ExtractionJournal journal, string message)
    {
        await Task.Run(journal.Rollback);
        _isInstalling = false;

        if (_closeAfterCancel)
        {
            Close();
            return;
        }

        ShowPage(1);
        ShowStatus(message);
    }

    private void ResetProgress()
    {
        InstallProgressBar.BeginAnimation(RangeBase.ValueProperty, null);
        InstallProgressBar.Value = 0;
        PercentText.Text = "0%";
        CurrentFileText.Text = string.Empty;
    }

    private void OnInstallProgress(InstallProgress progress)
    {
        double percent = Math.Clamp(progress.Percent, 0, 100);
        PercentText.Text = $"{percent:0}%";

        if (!string.IsNullOrEmpty(progress.CurrentFile))
            CurrentFileText.Text = progress.CurrentFile;

        // Плавное движение полосы вместо рывков
        var animation = new DoubleAnimation(percent, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        InstallProgressBar.BeginAnimation(RangeBase.ValueProperty, animation);
    }

    // ===== Ярлыки =====

    private List<string> CreateShortcuts(string directory, bool desktop, bool startMenu)
    {
        var warnings = new List<string>();
        if (!desktop && !startMenu)
            return warnings;

        string exePath = Path.Combine(directory, _meta.MainExecutable);
        if (string.IsNullOrWhiteSpace(_meta.MainExecutable) || !File.Exists(exePath))
        {
            warnings.Add("Главный исполняемый файл не найден, поэтому ярлыки не созданы.");
            return warnings;
        }

        string linkName = InstallerFormat.SanitizeFileName(_meta.AppName) + ".lnk";
        string description = string.IsNullOrWhiteSpace(_meta.Publisher)
            ? _meta.AppName
            : $"{_meta.AppName} — {_meta.Publisher}";

        if (desktop)
        {
            try
            {
                ShortcutCreator.CreateInSpecialFolder(
                    Environment.SpecialFolder.CommonDesktopDirectory,
                    Environment.SpecialFolder.DesktopDirectory,
                    null, linkName, exePath, directory, description);
            }
            catch (Exception ex)
            {
                warnings.Add("Не удалось создать ярлык на Рабочем столе: " + ex.Message);
            }
        }

        if (startMenu)
        {
            try
            {
                ShortcutCreator.CreateInSpecialFolder(
                    Environment.SpecialFolder.CommonPrograms,
                    Environment.SpecialFolder.Programs,
                    InstallerFormat.SanitizeFileName(_meta.AppName),
                    linkName, exePath, directory, description);
            }
            catch (Exception ex)
            {
                warnings.Add("Не удалось создать ярлык в меню «Пуск»: " + ex.Message);
            }
        }

        return warnings;
    }

    // ===== Экран 4: завершение =====

    private void ShowFinishPage(List<string> warnings)
    {
        FinishMessage.Text = $"«{_meta.AppName}» успешно установлена в папку {_installDirectory}.";

        if (warnings.Count > 0)
        {
            FinishWarningText.Text = string.Join(Environment.NewLine, warnings);
            FinishWarningText.Visibility = Visibility.Visible;
        }
        else
        {
            FinishWarningText.Visibility = Visibility.Collapsed;
        }

        ShowPage(3);
    }

    private void FinishAndClose()
    {
        if (RunAfterCheck.IsChecked == true)
            LaunchApplication();

        Close();
    }

    private void LaunchApplication()
    {
        string exePath = Path.Combine(_installDirectory, _meta.MainExecutable);
        if (!File.Exists(exePath))
        {
            MessageBox.Show(this, "Главный исполняемый файл не найден:\n" + exePath, "Запуск программы",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            // Установщик работает от администратора. Запуск через explorer.exe стартует программу
            // с обычными правами пользователя, а не с повышенными.
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exePath}\"") { UseShellExecute = true });
        }
        catch (Exception)
        {
            try
            {
                Process.Start(new ProcessStartInfo(exePath)
                {
                    WorkingDirectory = _installDirectory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось запустить программу:\n" + ex.Message, "Запуск программы",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
