using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DAWMerge.Desktop;

/// <summary>Cocoa window and WKWebView on the process main thread, using the Objective-C ABI.</summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class MacWindow
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static nint _app, _view, _window;
    private static DesktopSession _session = null!;
    private static bool _first = true;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Rect(double X, double Y, double Width, double Height);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Point(double X, double Y);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8, EntryPoint = "objc_getClass")]
    private static partial nint Class(string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8, EntryPoint = "sel_registerName")]
    private static partial nint Selector(string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_allocateClassPair(nint parent, string name, nuint size);
    [LibraryImport(ObjC)] private static partial void objc_registerClassPair(nint type);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial byte class_addMethod(nint type, nint name, nint implementation, string encoding);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint obj, nint method);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint obj, nint method, nint arg);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint obj, nint method, nint arg, nint other);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint FromText(nint obj, nint method, string text);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Window(nint obj, nint method, Rect rect, nuint style, nuint backing, byte defer);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint View(nint obj, nint method, Rect rect, nint configuration);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Timer(nint obj, nint method, double interval, nint target, nint action, nint info, byte repeats);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint MenuItem(nint obj, nint method, nint title, nint action, nint key);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Event(nint obj, nint method, nuint kind, Point location, nuint flags,
        double timestamp, nint window, nint context, short subtype, nint data1, nint data2);

    private static nint Text(string text) => FromText(Class("NSString"), Selector("stringWithUTF8String:"), text);
    private static nint New(string name) => Send(Class(name), Selector("new"));
    private static void Register(nint type, string name, nint method, string encoding)
    {
        if (class_addMethod(type, Selector(name), method, encoding) == 0)
        {
            throw new InvalidOperationException(name);
        }
    }

    public static int Run(DesktopSession session)
    {
        _session = session;
        _ = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        _ = NativeLibrary.Load("/System/Library/Frameworks/WebKit.framework/WebKit");
        var pool = New("NSAutoreleasePool");
        _app = Send(Class("NSApplication"), Selector("sharedApplication"));
        Send(_app, Selector("setActivationPolicy:"), 0);
        var type = objc_allocateClassPair(Class("NSObject"), "DAWMergeDelegate", 0);
        Register(type, "userContentController:didReceiveScriptMessage:",
            (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&Message, "v@:@@");
        Register(type, "webView:decidePolicyForNavigationAction:decisionHandler:",
            (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&Navigate, "v@:@@@?");
        Register(type, "tick:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Tick, "v@:@");
        Register(type, "windowWillClose:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Close, "v@:@");
        Register(type, "windowShouldClose:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&Closing, "c@:@");
        objc_registerClassPair(type);
        var owner = Send(type, Selector("new"));
        var rect = new Rect(0, 0, 1200, 780);
        _window = Window(Send(Class("NSWindow"), Selector("alloc")),
            Selector("initWithContentRect:styleMask:backing:defer:"), rect, 15, 2, 0);
        Send(_window, Selector("setTitle:"), Text("DAWMerge"));
        Send(_window, Selector("setDelegate:"), owner);
        Send(_window, Selector("setReleasedWhenClosed:"), 0);
        var config = New("WKWebViewConfiguration");
        var manager = Send(config, Selector("userContentController"));
        Send(manager, Selector("addScriptMessageHandler:name:"), owner, Text("desktop"));
        _view = View(Send(Class("WKWebView"), Selector("alloc")), Selector("initWithFrame:configuration:"), rect, config);
        Send(_view, Selector("setNavigationDelegate:"), owner);
        Send(_view, Selector("setAutoresizingMask:"), 18);
        Send(_window, Selector("setContentView:"), _view);
        var menu = New("NSMenu");
        AddMenu(menu, "DAWMerge", [("Quit DAWMerge", "performClose:", "q")]);
        AddMenu(menu, "Edit", [("Undo", "undo:", "z"), ("Cut", "cut:", "x"),
            ("Copy", "copy:", "c"), ("Paste", "paste:", "v"), ("Select All", "selectAll:", "a")]);
        Send(_app, Selector("setMainMenu:"), menu);
        Send(_window, Selector("center"));
        Send(_window, Selector("makeKeyAndOrderFront:"), 0);
        Send(_app, Selector("activateIgnoringOtherApps:"), 1);
        Send(_view, Selector("loadHTMLString:baseURL:"), Text(session.Document()), 0);
        var timer = Timer(Class("NSTimer"), Selector("scheduledTimerWithTimeInterval:target:selector:userInfo:repeats:"),
            0.025, owner, Selector("tick:"), 0, 1);
        Send(_app, Selector("run"));
        Send(timer, Selector("invalidate"));
        Send(pool, Selector("drain"));
        return session.Ready ? 0 : 1;
    }

    private static void AddMenu(nint bar, string title, (string Text, string Action, string Key)[] items)
    {
        var root = New("NSMenuItem");
        var menu = New("NSMenu");
        Send(menu, Selector("setTitle:"), Text(title));
        Send(bar, Selector("addItem:"), root);
        Send(root, Selector("setSubmenu:"), menu);
        foreach (var item in items)
        {
            _ = MenuItem(menu, Selector("addItemWithTitle:action:keyEquivalent:"),
                Text(item.Text), Selector(item.Action), Text(item.Key));
        }
    }

    [UnmanagedCallersOnly]
    private static void Message(nint self, nint method, nint manager, nint message)
    {
        var body = Send(message, Selector("body"));
        if (Send(body, Selector("isKindOfClass:"), Class("NSString")) != 0)
        {
            _session.Receive(Marshal.PtrToStringUTF8(Send(body, Selector("UTF8String"))));
        }
    }

    [UnmanagedCallersOnly]
    private static void Navigate(nint self, nint method, nint view, nint action, nint block)
    {
        var request = Send(action, Selector("request"));
        var url = Send(Send(request, Selector("URL")), Selector("absoluteString"));
        var permit = _first && Marshal.PtrToStringUTF8(Send(url, Selector("UTF8String"))) == "about:blank";
        _first = false;
        var invoke = (delegate* unmanaged<nint, nint, void>)((nint*)block)[2];
        invoke(block, permit ? 1 : 0);
    }

    [UnmanagedCallersOnly]
    private static byte Closing(nint self, nint method, nint sender) => _session.CanClose() ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static void Close(nint self, nint method, nint notification)
    {
        Send(_app, Selector("stop:"), self);
        // A close from the timer, rather than a mouse event, must wake nextEventMatchingMask.
        var wake = Event(Class("NSEvent"),
            Selector("otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:"),
            15, default, 0, 0, 0, 0, 0, 0, 0);
        Send(_app, Selector("postEvent:atStart:"), wake, 1);
    }

    [UnmanagedCallersOnly]
    private static void Tick(nint self, nint method, nint timer)
    {
        if (_session.ShouldExit)
        {
            Send(_window, Selector("close"));
        }
        else if (_session.Poll() is { } js)
        {
            Send(_view, Selector("evaluateJavaScript:completionHandler:"), Text(js), 0);
        }
    }
}
