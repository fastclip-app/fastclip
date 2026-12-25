using System.Diagnostics;
using System.Runtime.InteropServices;
using static FastClip.Win32;

namespace FastClip;

/// <summary>
/// Автообновление: раз в день узнаёт номер последней версии, скачивает её и ставит, когда человек отошёл от компьютера.
/// Копия из установщика обновляется установщиком, остальные заменой файлов. Состояние для окна лежит в настройке update.state: «вид|версия или причина».
/// </summary>
static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint Size, Time; }
    [LibraryImport("user32.dll")] private static partial int GetLastInputInfo(LASTINPUTINFO* i);

    const long Day = 86_400_000, Hour = 3_600_000; const uint AwayMs = 5 * 60_000;
    static readonly Version Me = Update.Of(typeof(Program).Assembly);
    static readonly string AppDir = AppContext.BaseDirectory.TrimEnd('\\'), UpdateDir = Path.Combine(AppDir, "update");
    static string _home = Update.Home, _stage = ""; static long _nextCheck; static volatile bool _auto, _checking; static volatile Version? _fresh; static Version? _broken;

    static bool Installed => File.Exists(Path.Combine(AppDir, "unins000.exe"));
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static void State(string s) => Work.Add(() => { _store.Set("update.state", s); PostMessageW(_uiWnd, Ipc.Status, 0, 0); });

    /// <summary>До запуска потоков: читает настройки и смотрит, чем кончилось прошлое обновление.</summary>
    static string BeginUpdates()
    {
        int i = Array.IndexOf(_args, "--update-from"); if (i >= 0 && i + 1 < _args.Length) _home = _args[i + 1]; // для проверки: свой сервер
        _auto = _store.Get("update.auto") != "0"; long last = long.TryParse(_store.Get("update.last"), out long l) ? l : 0;
        _nextCheck = Math.Max(last + Day, Now + 2 * 60_000); if (last > Now) _nextCheck = Now + 2 * 60_000; // часы переводили назад
        _broken = Update.Parse(_store.Get("update.broken")); string from = _store.Get("update.from"), state = ""; bool done = false;
        if (Update.Parse(from) is { } was) { done = Me > was; if (!done) { state = "error|новая версия не установилась, осталась прежняя"; _nextCheck = Now + Day; _broken = Update.Parse(_store.Get("update.to")); _store.Set("update.broken", _broken?.ToString() ?? ""); } _store.Set("update.from", ""); }
        _store.Set("update.state", state);
        new Thread(() => { for (int k = 0; k < 20 && Directory.Exists(UpdateDir) && !_checking && _fresh is null; k++) { Thread.Sleep(15_000); if (!_checking && _fresh is null) Clean(); } }) { IsBackground = true, Priority = ThreadPriority.Lowest }.Start();
        return done ? $"Установлена версия {Me}" : "";
    }

    static void Clean() { try { if (Directory.Exists(UpdateDir)) Directory.Delete(UpdateDir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    /// <summary>Раз в минуту.</summary>
    static void UpdateTick()
    {
        if (!_auto || _checking) return;
        if (_fresh is null) { if (Now >= _nextCheck) Check(false); return; }
        var i = new LASTINPUTINFO { Size = 8 }; if (GetLastInputInfo(&i) == 0 || (uint)Environment.TickCount - i.Time < AwayMs) return;
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid); if (_ui is { } u && pid == u.Id) return; // окно истории открыто
        if (Interlocked.Read(ref _queued) == 0) ApplyUpdate();
    }

    static void Check(bool byHand)
    {
        if (_checking) return; _checking = true;
        new Thread(() =>
        {
            Version? v = null;
            try
            {
                State("checking"); v = Update.Latest(_home); _nextCheck = Now + Day; string at = Now.ToString(); Work.Add(() => _store.Set("update.last", at));
                if (v is null || v <= Me) { State("latest"); return; }
                if (!byHand && v == _broken) { State($"error|версия {v} на этом компьютере не запустилась"); return; } // сама ждёт следующей, вручную можно повторить
                State("loading|" + v); Log.Write($"обновление: есть версия {v}, загружаю");
                try { Clean(); Directory.CreateDirectory(UpdateDir); } catch (UnauthorizedAccessException) { State("manual|" + v); return; }
                _stage = Installed ? Update.Fetch(_home, v, $"FastClip-{v}-setup.exe", UpdateDir) : Update.Unpack(Update.Fetch(_home, v, $"FastClip-{v}-portable.zip", UpdateDir), UpdateDir);
                _fresh = v; State("ready|" + v); Log.Write($"обновление: версия {v} готова к установке");
            }
            catch (Exception e) { _nextCheck = Now + Hour; Log.Write("обновление: " + e.Message); State("error|" + e.Message); Clean(); }
            finally { _checking = false; }
        }) { IsBackground = true, Name = "update", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary>Только из главного потока. Всё, что скопировано, успевает записаться: выход дожидается писателя.</summary>
    static void ApplyUpdate()
    {
        if (_fresh is null || _exiting) return;
        string from = Me.ToString(), to = _fresh.ToString(); Work.Add(() => { _store.Set("update.from", from); _store.Set("update.to", to); }); Log.Write($"обновление: ставлю версию {_fresh}");
        try
        {
            if (Installed)
            {
                // установщик сам закроет программу и запустит новую
                int d = Array.IndexOf(_args, "--data"); string data = d >= 0 && d + 1 < _args.Length ? $" /data=\"{_args[d + 1]}\"" : "";
                using var p = Process.Start(new ProcessStartInfo(_stage, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /update=1 /DIR=\"{AppDir}\"{data}{(_args.Contains("--no-ui") ? " /noui=1" : "")}") { UseShellExecute = false });
                _fresh = null; _nextCheck = Now + Day; return; // если установщик не справился, программа продолжает работать
            }
            string helper = Path.Combine(UpdateDir, "apply.exe"); File.Copy(Environment.ProcessPath!, helper, true);
            var s = new ProcessStartInfo(helper) { UseShellExecute = false, WorkingDirectory = AppDir };
            foreach (var a in (string[])["--apply", AppDir, _stage, Environment.ProcessId.ToString(), Log.File, .. _args]) s.ArgumentList.Add(a);
            using var q = Process.Start(s); PostQuitMessage(0);
        }
        catch (Exception e) { _fresh = null; _nextCheck = Now + Day; Log.Write("обновление: " + e.Message); State("error|" + e.Message); }
    }
}
