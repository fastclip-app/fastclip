using static FastClip.Win32;

namespace FastClip;

/// <summary>Сообщения между FastClip.exe и FastClip.UI.exe. Номер записи помещается в LPARAM.</summary>
public static class Ipc
{
    const uint App = 0x8000;
    // к фоновой программе
    public const uint UiReady = App + 1, ShowUi = App + 2, Quit = App + 15;
    // действия над записями, посылаются пачкой через SendMany
    public const uint Pin = 1, Unpin = 2, Delete = 3, Undelete = 4;
    // к окну
    public const uint Show = App + 20, NewClip = App + 21, Changed = App + 22, Status = App + 23;
    public const nuint SettingId = 0x46435331; // WM_COPYDATA: "ключ\0значение" в UTF-16
    public const nuint ManyId = 0x46435332;    // WM_COPYDATA: действие и номера записей, всё по 8 байт

    /// <summary>Своё имя класса для каждой папки истории: тестовая копия не мешает настоящей.</summary>
    public static string AgentClass(string dir) => "FastClip.Agent." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Unicode.GetBytes(Path.GetFullPath(dir).TrimEnd('\\').ToUpperInvariant())), 0, 6);
    public static nint Agent(string dir) => FindWindowW(AgentClass(dir), null);

    public static unsafe bool SendMany(string dir, uint action, IReadOnlyCollection<long> ids)
    {
        long[] all = [action, .. ids];
        fixed (long* p = all)
        {
            var d = new COPYDATASTRUCT { Id = ManyId, Size = (uint)all.Length * 8, Data = p };
            nint h = Agent(dir);
            return h != 0 && SendMessageTimeoutW(h, 0x4A, 0, (nint)(&d), 2, 5000, out _) != 0;
        }
    }

    public static unsafe bool SendSetting(string dir, string key, string value)
    {
        string s = key + "\0" + value;
        fixed (char* p = s)
        {
            var d = new COPYDATASTRUCT { Id = SettingId, Size = (uint)s.Length * 2, Data = p };
            nint h = Agent(dir);
            return h != 0 && SendMessageTimeoutW(h, 0x4A, 0, (nint)(&d), 2, 3000, out _) != 0;
        }
    }
}

public static class Paths
{
    const string Key = @"Software\FastClip";
    /// <summary>Папка истории: --data, затем data рядом с программой в переносной версии, затем реестр, затем %LOCALAPPDATA%\FastClip.</summary>
    public static string Data(string[] args)
    {
        int i = Array.IndexOf(args, "--data");
        if (i >= 0 && i + 1 < args.Length) return Path.GetFullPath(args[i + 1]);
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"))) return Path.Combine(AppContext.BaseDirectory, "data");
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
        return k?.GetValue("DataDir") as string is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastClip");
    }
}

/// <summary>Журнал без содержимого буфера: только события, размеры и ошибки.</summary>
public static class Log
{
    static readonly Lock Gate = new();
    public static string File = "";
    public static void Write(string s)
    {
        if (File.Length == 0) return;
        lock (Gate)
            try
            {
                if (new FileInfo(File) is { Exists: true, Length: > 1 << 20 }) System.IO.File.Move(File, File + ".old", true);
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {s}\n");
            }
            catch (IOException) { }
    }
}
