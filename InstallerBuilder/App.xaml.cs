using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace InstallerBuilder;

public partial class App : Application
{
    public App()
    {
        // Необработанные ошибки интерфейса показываем сообщением, а не аварийным закрытием
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Ошибка конструктора", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
    }
}
