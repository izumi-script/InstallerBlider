using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows;

namespace InstallerStub;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Необработанные ошибки интерфейса показываем сообщением, а не аварийным закрытием
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Ошибка установщика", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath))
        {
            using var process = Process.GetCurrentProcess();
            exePath = process.MainModule?.FileName;
        }

        if (string.IsNullOrEmpty(exePath))
        {
            MessageBox.Show("Не удалось определить путь к файлу установщика.", "Ошибка установщика",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        InstallerPayload? payload;
        try
        {
            payload = InstallerPayload.TryOpen(exePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось прочитать данные установщика.\n\n" + ex.Message, "Ошибка установщика",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // Данных в конце файла нет — это «голый» шаблон, а не собранный установщик
        if (payload == null)
        {
            MessageBox.Show("Это шаблон установщика. Используйте Builder для сборки.", "Шаблон установщика",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        var window = new MainWindow(payload);
        MainWindow = window;
        window.Show();
    }
}
