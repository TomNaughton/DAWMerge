using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DAWMerge.Desktop;

// Windows x64 COM ABI. Slots are from the original ICoreWebView2 interfaces.
// The callback objects are rooted until the apartment and its controller close.
internal static unsafe partial class WindowsWindow
{
    private static nint _controller;
    private static nint _view;
    private static bool _loaded;

    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    private static void Initialize()
    {
        const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\ClientState\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        var runtime = Registry.GetValue(key, "EBWebView", null) as string;
        const string binary = @"EBWebView\x64\EmbeddedBrowserWebView.dll";
        var dll = Path.Combine(Environment.SystemDirectory, "Microsoft-Edge-WebView", binary);
        if (runtime is not null && Path.IsPathFullyQualified(runtime) && File.Exists(Path.Combine(runtime, binary)))
        {
            dll = Path.Combine(runtime, binary);
        }

        if (!NativeLibrary.TryLoad(dll, out var library) ||
            !NativeLibrary.TryGetExport(library, "CreateWebViewEnvironmentWithOptionsInternal", out var address))
        {
            throw new InvalidOperationException("Windows WebView2 is unavailable. Install or repair the Microsoft WebView2 Runtime and reopen DAWMerge.");
        }

        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DAWMerge", "Window");
        fixed (char* path = profile)
        {
            var create = (delegate* unmanaged[Stdcall]<int, int, char*, nint, nint, int>)address;
            Marshal.ThrowExceptionForHR(create(1, 0, path, 0, Handler(0)));
        }
    }

    private static readonly Guid[] Interfaces =
    [
        new("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d"), // environment created
        new("6c4819f3-c9b7-4260-8127-c9f5bde7f68c"), // controller created
        new("9adbe429-f36d-432b-9ddc-f8881fbd76e3"), // navigation
        new("d4c185fe-c81c-4989-97af-2d3fa7ab5651"), // popup
        new("57213f19-00e6-49fa-8e07-898ea01ecbd2"), // message
    ];

    private static nint Handler(int index)
    {
        // WebView2 may release handlers after Close. Keep the five small vtables
        // alive for the type's lifetime, including during apartment shutdown.
        var obj = (nint*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(WindowsWindow), 6 * sizeof(nint));
        obj[0] = (nint)(obj + 2);
        obj[1] = index;
        obj[2] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&Query;
        obj[3] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Retain;
        obj[4] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Retain;
        obj[5] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, int>)&Invoke;
        return (nint)obj;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Retain(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Query(nint self, Guid* id, nint* result)
    {
        var ok = *id == Interfaces[((nint*)self)[1]] || *id == new Guid("00000000-0000-0000-c000-000000000046");
        *result = ok ? self : 0;
        return ok ? 0 : unchecked((int)0x80004002);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Invoke(nint self, nint sender, nint data)
    {
        try
        {
            switch (((nint*)self)[1])
            {
                case 0:
                    _session.Trace("Environment initialized");
                    Marshal.ThrowExceptionForHR((int)sender);
                    var create = (delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Slot(data, 3);
                    Marshal.ThrowExceptionForHR(create(data, _window, Handler(1)));
                    break;
                case 1:
                    _session.Trace("Controller initialized");
                    Marshal.ThrowExceptionForHR((int)sender);
                    Attach(data);
                    break;
                case 2:
                    var uri = ReadString(data, 3);
                    _session.Trace("Navigation " + uri?[..Math.Min(25, uri.Length)]);
                    if (_loaded || (uri != "about:blank" &&
                        uri?.StartsWith("data:text/html;", StringComparison.Ordinal) != true))
                    {
                        SetFlag(data, 8, 1);
                    }

                    _loaded = true;
                    break;
                case 3:
                    SetFlag(data, 6, 1);
                    break;
                case 4:
                    var origin = ReadString(data, 3);
                    _session.Trace("Message " + origin?[..Math.Min(25, origin.Length)]);
                    if (origin == "about:blank")
                    {
                        _session.Receive(ReadString(data, 5));
                    }

                    break;
            }

            return 0;
        }
        catch (Exception ex)
        {
            Fail(ex);
            return ex.HResult;
        }
    }

    private static void SetFlag(nint instance, int slot, int value) =>
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(instance, slot))(instance, value));

    private static nint Get(nint instance, int slot)
    {
        nint value = 0;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(instance, slot))(instance, &value));
        return value;
    }

    private static string? ReadString(nint instance, int slot)
    {
        var pointer = Get(instance, slot);
        try
        {
            return Marshal.PtrToStringUni(pointer);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    private static void Subscribe(int slot, int index)
    {
        long token;
        var add = (delegate* unmanaged[Stdcall]<nint, nint, long*, int>)Slot(_view, slot);
        Marshal.ThrowExceptionForHR(add(_view, Handler(index), &token));
    }

    private static void Attach(nint controller)
    {
        Marshal.AddRef(controller);
        _controller = controller;
        _view = Get(controller, 25);
        var settings = Get(_view, 3);
        try
        {
            SetFlag(settings, 12, 0); // dev tools
            SetFlag(settings, 14, 0); // context menus
            SetFlag(settings, 16, 0); // host objects
        }
        finally
        {
            Marshal.Release(settings);
        }

        Subscribe(7, 2);
        Subscribe(44, 3);
        Subscribe(34, 4);
        Resize();
        SetFlag(controller, 4, 1);
        fixed (char* html = _session.Document())
        {
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, char*, int>)Slot(_view, 6))(_view, html));
        }
    }

    private static void Resize()
    {
        Bounds rect;
        if (_controller != 0 && GetClientRect(_window, &rect) != 0)
        {
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, Bounds, int>)Slot(_controller, 6))(_controller, rect));
        }
    }

    private static void Evaluate(string script)
    {
        _session.Trace("Sending response");
        fixed (char* code = script)
        {
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, char*, nint, int>)Slot(_view, 29))(_view, code, 0));
        }
    }

    private static void CloseView()
    {
        if (_controller != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(_controller, 24))(_controller);
            if (_view != 0)
            {
                Marshal.Release(_view);
            }

            Marshal.Release(_controller);
            _controller = _view = 0;
        }
    }
}
