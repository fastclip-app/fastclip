using System.Runtime.InteropServices;

namespace FastClip;

/// <summary>Прямые вызовы Windows. Только то, что нужно приложению.</summary>
public static unsafe partial class Win32
{
    const string U = "user32.dll", K = "kernel32.dll", Sh = "shell32.dll", A = "advapi32.dll";

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public nint Hwnd; public uint Message; public nuint W; public nint L; public uint Time; public POINT Pt; }
    [StructLayout(LayoutKind.Sequential)]
    public struct WNDCLASSEXW
    {
        public uint Size, Style; public delegate* unmanaged<nint, uint, nuint, nint, nint> Proc;
        public int ClsExtra, WndExtra; public nint Instance, Icon, Cursor, Background; public char* Menu, Name; public nint IconSm;
    }
    [StructLayout(LayoutKind.Sequential)] public struct COPYDATASTRUCT { public nuint Id; public uint Size; public void* Data; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] public struct INPUT { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public KEYBDINPUT Key; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public uint Size; public RECT Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATAW
    {
        public uint Size; public nint Hwnd; public uint Id, Flags, Callback; public nint Icon;
        public fixed char Tip[128]; public uint State, StateMask; public fixed char Info[256];
        public uint Version; public fixed char InfoTitle[64]; public uint InfoFlags; public Guid Item; public nint BalloonIcon;
    }

    // --- окна и сообщения ---
    [LibraryImport(U, SetLastError = true)] public static partial ushort RegisterClassExW(in WNDCLASSEXW c);
    [LibraryImport(U, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateWindowExW(uint ex, string cls, string? name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint p);
    [LibraryImport(U)] public static partial nint DefWindowProcW(nint h, uint m, nuint w, nint l);
    [LibraryImport(U)] public static partial int GetMessageW(out MSG m, nint h, uint a, uint b);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool TranslateMessage(in MSG m);
    [LibraryImport(U)] public static partial nint DispatchMessageW(in MSG m);
    [LibraryImport(U)] public static partial void PostQuitMessage(int code);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool PostMessageW(nint h, uint m, nuint w, nint l);
    [LibraryImport(U)] public static partial nint SendMessageTimeoutW(nint h, uint m, nuint w, nint l, uint flags, uint ms, out nuint result);
    [LibraryImport(U, StringMarshalling = StringMarshalling.Utf16)] public static partial uint RegisterWindowMessageW(string s);
    [LibraryImport(U, StringMarshalling = StringMarshalling.Utf16)] public static partial nint FindWindowW(string? cls, string? name);
    [LibraryImport(U)] public static partial nuint SetTimer(nint h, nuint id, uint ms, nint proc);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool KillTimer(nint h, nuint id);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsWindow(nint h);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsHungAppWindow(nint h);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ShowWindow(nint h, int cmd);
    [LibraryImport(U)] public static partial nint GetForegroundWindow();
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetForegroundWindow(nint h);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AllowSetForegroundWindow(uint pid);
    [LibraryImport(U)] public static partial uint GetWindowThreadProcessId(nint h, out uint pid);
    [LibraryImport(U)] public static partial int GetWindowTextW(nint h, char* s, int n);
    [LibraryImport(U)] public static partial int GetClassNameW(nint h, char* s, int n);
    [LibraryImport(U)] public static partial nint GetAncestor(nint h, uint f);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint f);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetWindowRect(nint h, out RECT r);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsZoomed(nint h);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsIconic(nint h);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowSubclass(nint h, delegate* unmanaged<nint, uint, nuint, nint, nuint, nuint, nint> proc, nuint id, nuint data);
    [LibraryImport("comctl32.dll")] public static partial nint DefSubclassProc(nint h, uint m, nuint w, nint l);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(out POINT p);
    [LibraryImport(U)] public static partial nint MonitorFromPoint(POINT p, uint f);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetMonitorInfoW(nint m, ref MONITORINFO i);
    [LibraryImport("shcore.dll")] public static partial int GetDpiForMonitor(nint m, int type, out uint x, out uint y);
    [LibraryImport("dwmapi.dll")] public static partial int DwmSetWindowAttribute(nint h, int attr, in int v, int size);

    [LibraryImport(U, StringMarshalling = StringMarshalling.Utf16)] public static partial int MessageBoxW(nint h, string text, string title, uint f);

    // --- буфер обмена ---
    [LibraryImport(U, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AddClipboardFormatListener(nint h);
    [LibraryImport(U, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool OpenClipboard(nint h);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseClipboard();
    [LibraryImport(U, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EmptyClipboard();
    [LibraryImport(U)] public static partial nint GetClipboardData(uint f);
    [LibraryImport(U, SetLastError = true)] public static partial nint SetClipboardData(uint f, nint h);
    [LibraryImport(U)] public static partial uint EnumClipboardFormats(uint f);
    [LibraryImport(U)] public static partial int CountClipboardFormats();
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsClipboardFormatAvailable(uint f);
    [LibraryImport(U)] public static partial uint GetClipboardSequenceNumber();
    [LibraryImport(U)] public static partial nint GetClipboardOwner();
    [LibraryImport(U, StringMarshalling = StringMarshalling.Utf16)] public static partial uint RegisterClipboardFormatW(string s);
    [LibraryImport(K)] public static partial nint GlobalAlloc(uint f, nuint n);
    [LibraryImport(K)] public static partial nint GlobalFree(nint h);
    [LibraryImport(K)] public static partial void* GlobalLock(nint h);
    [LibraryImport(K)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GlobalUnlock(nint h);
    [LibraryImport(K)] public static partial nuint GlobalSize(nint h);

    // --- ввод, горячая клавиша, трей ---
    [LibraryImport(U)] public static partial uint SendInput(uint n, INPUT* p, int size);
    [LibraryImport(U)] public static partial short GetAsyncKeyState(int vk);
    [LibraryImport(U)] public static partial uint MapVirtualKeyW(uint c, uint t);
    [LibraryImport(U, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool RegisterHotKey(nint h, int id, uint mod, uint vk);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool UnregisterHotKey(nint h, int id);
    [LibraryImport(Sh)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool Shell_NotifyIconW(uint msg, ref NOTIFYICONDATAW d);
    [LibraryImport(U)] public static partial nint LoadIconW(nint inst, nint name);
    [LibraryImport(U)] public static partial nint CreatePopupMenu();
    [LibraryImport(U, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AppendMenuW(nint m, uint f, nuint id, string? s);
    [LibraryImport(U)] public static partial int TrackPopupMenuEx(nint m, uint f, int x, int y, nint h, nint p);
    [LibraryImport(U)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyMenu(nint m);

    // --- процессы ---
    [LibraryImport(K)] public static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport(K)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseHandle(nint h);
    [LibraryImport(K)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool QueryFullProcessImageNameW(nint p, uint f, char* s, ref uint n);
    [LibraryImport(K)] public static partial nint GetCurrentProcess();
    [LibraryImport(A)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool OpenProcessToken(nint p, uint access, out nint t);
    [LibraryImport(A)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetTokenInformation(nint t, int cls, void* p, uint n, out uint ret);
    [LibraryImport(A)] public static partial uint* GetSidSubAuthority(nint sid, uint i);
    [LibraryImport(A)] public static partial byte* GetSidSubAuthorityCount(nint sid);

    public static string WindowText(nint h) { var b = stackalloc char[512]; int n = GetWindowTextW(h, b, 512); return new string(b, 0, n); }
    public static string ClassName(nint h) { var b = stackalloc char[256]; int n = GetClassNameW(h, b, 256); return new string(b, 0, n); }

    public static string ProcessPath(uint pid)
    {
        nint p = pid == 0 ? 0 : OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (p == 0) return "";
        try { var b = stackalloc char[1024]; uint n = 1024; return QueryFullProcessImageNameW(p, 0, b, ref n) ? new string(b, 0, (int)n) : ""; }
        finally { CloseHandle(p); }
    }

    /// <summary>Уровень целостности процесса. int.MaxValue, если узнать нельзя (значит, выше нашего).</summary>
    public static int Integrity(uint pid)
    {
        nint p = pid == 0 ? 0 : OpenProcess(0x1000, false, pid), t = 0;
        if (p == 0) return int.MaxValue;
        try
        {
            if (!OpenProcessToken(p, 8 /* TOKEN_QUERY */, out t)) return int.MaxValue;
            byte* b = stackalloc byte[256];
            if (!GetTokenInformation(t, 25 /* TokenIntegrityLevel */, b, 256, out _)) return int.MaxValue;
            nint sid = *(nint*)b;
            return (int)*GetSidSubAuthority(sid, (uint)(*GetSidSubAuthorityCount(sid) - 1));
        }
        finally { if (t != 0) CloseHandle(t); CloseHandle(p); }
    }
}
