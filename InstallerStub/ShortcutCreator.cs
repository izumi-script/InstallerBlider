using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;

namespace InstallerStub;

/// <summary>
/// Создание .lnk-ярлыков чистым C# через COM-интерфейсы оболочки Windows (IShellLink + IPersistFile).
/// Никаких ссылок на IWshRuntimeLibrary и сторонних пакетов не требуется.
/// Вызывать нужно из STA-потока (поток интерфейса WPF подходит).
/// </summary>
internal static class ShortcutCreator
{
    /// <summary>Создаёт один ярлык по указанному пути (папка создаётся при необходимости).</summary>
    public static void Create(string shortcutPath, string targetPath, string workingDirectory, string description)
    {
        string? folder = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLinkCoClass();
            link.SetPath(targetPath);
            link.SetWorkingDirectory(workingDirectory);
            link.SetDescription(description);
            link.SetIconLocation(targetPath, 0);

            ((IPersistFileW)link).Save(shortcutPath, false);
        }
        finally
        {
            if (link != null)
                Marshal.FinalReleaseComObject(link);
        }
    }

    /// <summary>
    /// Создаёт ярлык в общей папке (для всех пользователей); если прав не хватает — в папке текущего пользователя.
    /// Возвращает путь созданного ярлыка.
    /// </summary>
    /// <param name="commonFolder">Общая папка, например CommonDesktopDirectory.</param>
    /// <param name="userFolder">Папка пользователя, например DesktopDirectory.</param>
    /// <param name="subFolder">Необязательная вложенная папка (для меню «Пуск»).</param>
    public static string CreateInSpecialFolder(
        Environment.SpecialFolder commonFolder,
        Environment.SpecialFolder userFolder,
        string? subFolder,
        string linkName,
        string targetPath,
        string workingDirectory,
        string description)
    {
        string commonPath = BuildPath(commonFolder, subFolder, linkName);
        if (commonPath.Length > 0)
        {
            try
            {
                Create(commonPath, targetPath, workingDirectory, description);
                return commonPath;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
            {
                // Нет прав на общую папку — пробуем папку текущего пользователя
            }
        }

        string userPath = BuildPath(userFolder, subFolder, linkName);
        if (userPath.Length == 0)
            throw new DirectoryNotFoundException("Не удалось определить папку для ярлыка.");

        Create(userPath, targetPath, workingDirectory, description);
        return userPath;
    }

    private static string BuildPath(Environment.SpecialFolder folder, string? subFolder, string linkName)
    {
        string root = Environment.GetFolderPath(folder);
        if (string.IsNullOrEmpty(root))
            return string.Empty;

        return string.IsNullOrEmpty(subFolder)
            ? Path.Combine(root, linkName)
            : Path.Combine(root, subFolder, linkName);
    }
}

// ----- Объявления COM-интерфейсов оболочки -----

[ComImport]
[Guid("00021401-0000-0000-C000-000000000046")]
internal class ShellLinkCoClass
{
}

[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("000214F9-0000-0000-C000-000000000046")]
internal interface IShellLinkW
{
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
    void GetIDList(out IntPtr ppidl);
    void SetIDList(IntPtr pidl);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
    void GetHotkey(out short pwHotkey);
    void SetHotkey(short wHotkey);
    void GetShowCmd(out int piShowCmd);
    void SetShowCmd(int iShowCmd);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
    void Resolve(IntPtr hwnd, int fFlags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
}

[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("0000010b-0000-0000-C000-000000000046")]
internal interface IPersistFileW
{
    // Из IPersist
    void GetClassID(out Guid pClassID);

    // Из IPersistFile
    [PreserveSig]
    int IsDirty();
    void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, int dwMode);
    void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
    void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
    void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
}
