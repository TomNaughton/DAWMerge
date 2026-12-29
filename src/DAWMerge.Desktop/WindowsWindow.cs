using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DAWMerge.Desktop;

[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsWindow
{
    private const string User = "user32.dll";
    private static nint _window;
    private static DesktopSession _session = null!;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> Procedure;
        public int ClassBytes, WindowBytes;
        public nint Instance, Icon, Cursor, Background, Menu;
        public char* Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport(User)] private static partial ushort RegisterClassW(WindowClass* definition);
    [LibraryImport(User)] private static partial nint CreateWindowExW(uint extra, char* type, char* title,
        uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [LibraryImport(User)] private static partial int GetMessageW(void* message, nint window, uint min, uint max);
    [LibraryImport(User)] private static partial nint DispatchMessageW(void* message);
    [LibraryImport(User)] private static partial int TranslateMessage(void* message);
    [LibraryImport(User)] private static partial nint DefWindowProcW(nint hwnd, uint id, nuint w, nint l);
    [LibraryImport(User)] private static partial void PostQuitMessage(int code);
    [LibraryImport(User)] private static partial int GetClientRect(nint hwnd, Bounds* rect);
    [LibraryImport(User)] private static partial nuint SetTimer(nint hwnd, nuint id, uint interval, nint callback);
    [LibraryImport(User)] private static partial int SetProcessDpiAwarenessContext(nint context);
    [LibraryImport(User)] private static partial int GetSystemMetrics(int index);
    [LibraryImport(User)] private static partial uint GetDpiForSystem();
    [LibraryImport(User)] private static partial nint LoadCursorW(nint module, nint cursor);
    [LibraryImport(User, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hwnd, string text, string caption, uint flags);
    [LibraryImport("kernel32.dll")] private static partial nint GetModuleHandleW(nint name);
    [LibraryImport("ole32.dll")] private static partial int OleInitialize(nint reserved);
    [LibraryImport("ole32.dll")] private static partial void OleUninitialize();

    public static int Run(DesktopSession session)
    {
        _session = session;
        _ = SetProcessDpiAwarenessContext(-4);
        Marshal.ThrowExceptionForHR(OleInitialize(0));
        try
        {
            fixed (char* name = "DAWMerge")
            {
                var instance = GetModuleHandleW(0);
                var wc = new WindowClass { Procedure = &Handle, Instance = instance, Name = name,
                    Cursor = LoadCursorW(0, 32512), Background = 6 };
                var dpi = (int)GetDpiForSystem();
                var width = Math.Min(GetSystemMetrics(0) * 95 / 100, 1280 * dpi / 96);
                var height = Math.Min(GetSystemMetrics(1) * 90 / 100, 900 * dpi / 96);
                if (RegisterClassW(&wc) == 0)
                {
                    throw new InvalidOperationException("Could not register the DAWMerge window.");
                }

                _window = CreateWindowExW(0, name, name, 0x10CF0000, (GetSystemMetrics(0) - width) / 2,
                    (GetSystemMetrics(1) - height) / 2, width, height, 0, 0, instance, 0);
            }

            if (_window == 0 || SetTimer(_window, 1, 25, 0) == 0)
            {
                throw new InvalidOperationException("Could not open the DAWMerge window.");
            }

            Initialize();
            var message = stackalloc byte[64];
            while (GetMessageW(message, 0, 0, 0) > 0)
            {
                _ = TranslateMessage(message);
                DispatchMessageW(message);
            }

            return _failed || !_session.Ready ? 1 : 0;
        }
        catch (Exception ex)
        {
            Fail(ex);
            return 1;
        }
        finally
        {
            CloseView();
            OleUninitialize();
        }
    }

    private static bool _failed;
    private static void Fail(Exception ex)
    {
        if (!_failed)
        {
            _failed = true;
            _session.Trace(ex.ToString());
            MessageBoxW(_window, ex.Message, "DAWMerge", 16);
            PostQuitMessage(1);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Handle(nint hwnd, uint id, nuint w, nint l)
    {
        try
        {
            switch (id)
            {
                case 2: // WM_DESTROY
                    PostQuitMessage(0);
                    return 0;
                case 5: // WM_SIZE
                    Resize();
                    return 0;
                case 16 when !_session.CanClose(): // WM_CLOSE
                    return 0;
                case 275: // WM_TIMER
                    if (_session.ShouldExit)
                    {
                        PostQuitMessage(0);
                        return 0;
                    }

                    if (_session.Poll() is { } script)
                    {
                        Evaluate(script);
                    }

                    return 0;
            }
        }
        catch (Exception ex)
        {
            Fail(ex);
        }

        return DefWindowProcW(hwnd, id, w, l);
    }
}
