using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DAWMerge.Desktop;

/// <summary>Uses the desktop's installed GTK3 and WebKitGTK 4.1 services.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class LinuxWindow
{
    private const string Gtk = "libgtk-3.so.0";
    private const string Web = "libwebkit2gtk-4.1.so.0";
    private const string Glib = "libglib-2.0.so.0";
    private static DesktopSession _session = null!;
    private static nint _view;
    private static bool _first = true;

    [LibraryImport(Gtk)] private static partial int gtk_init_check(nint argc, nint argv);
    [LibraryImport(Gtk)] private static partial nint gtk_window_new(int type);
    [LibraryImport(Gtk, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void gtk_window_set_title(nint window, string title);
    [LibraryImport(Gtk)] private static partial void gtk_window_set_default_size(nint window, int width, int height);
    [LibraryImport(Gtk)] private static partial void gtk_container_add(nint window, nint child);
    [LibraryImport(Gtk)] private static partial void gtk_widget_show_all(nint window);
    [LibraryImport(Gtk)] private static partial void gtk_main();
    [LibraryImport(Gtk)] private static partial void gtk_main_quit();
    [LibraryImport(Gtk, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint gtk_message_dialog_new(nint parent, int flags, int kind, int buttons, string text);
    [LibraryImport(Gtk)] private static partial int gtk_dialog_run(nint dialog);
    [LibraryImport("libgobject-2.0.so.0", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nuint g_signal_connect_data(nint obj, string signal, nint callback, nint data, nint destroy, int flags);
    [LibraryImport(Glib)] private static partial uint g_timeout_add(uint interval, delegate* unmanaged<nint, int> callback, nint data);
    [LibraryImport(Glib)] private static partial void g_free(nint memory);
    [LibraryImport(Web)] private static partial nint webkit_web_view_new();
    [LibraryImport(Web)] private static partial nint webkit_web_view_get_user_content_manager(nint view);
    [LibraryImport(Web, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int webkit_user_content_manager_register_script_message_handler(nint manager, string name);
    [LibraryImport(Web, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void webkit_web_view_load_html(nint view, string html, nint uri);
    [LibraryImport(Web, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void webkit_web_view_evaluate_javascript(nint view, string js, nint length,
        nint world, nint source, nint cancel, nint callback, nint data);
    [LibraryImport(Web)] private static partial void webkit_policy_decision_ignore(nint decision);
    [LibraryImport(Web)] private static partial nint webkit_javascript_result_get_js_value(nint result);
    [LibraryImport("libjavascriptcoregtk-4.1.so.0")] private static partial nint jsc_value_to_string(nint value);

    public static int Run(DesktopSession session)
    {
        _session = session;
        if (gtk_init_check(0, 0) == 0)
        {
            return 1;
        }

        if (!NativeLibrary.TryLoad(Web, out var engine) ||
            !NativeLibrary.TryGetExport(engine, "webkit_web_view_evaluate_javascript", out _))
        {
            var dialog = gtk_message_dialog_new(0, 1, 3, 2,
                "DAWMerge needs WebKitGTK 4.1 (2.40 or newer). Install it from your system software manager and reopen DAWMerge.");
            _ = gtk_dialog_run(dialog);
            return 1;
        }

        var window = gtk_window_new(0);
        gtk_window_set_title(window, "DAWMerge");
        gtk_window_set_default_size(window, 1200, 800);
        _view = webkit_web_view_new();
        var manager = webkit_web_view_get_user_content_manager(_view);
        _ = g_signal_connect_data(window, "destroy", (nint)(delegate* unmanaged<nint, nint, void>)&Quit, 0, 0, 0);
        _ = g_signal_connect_data(window, "delete-event", (nint)(delegate* unmanaged<nint, nint, nint, int>)&Closing, 0, 0, 0);
        _ = g_signal_connect_data(manager, "script-message-received::desktop",
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&Message, 0, 0, 0);
        _ = g_signal_connect_data(_view, "decide-policy",
            (nint)(delegate* unmanaged<nint, nint, int, nint, int>)&Policy, 0, 0, 0);
        if (webkit_user_content_manager_register_script_message_handler(manager, "desktop") == 0)
        {
            return 1;
        }

        gtk_container_add(window, _view);
        webkit_web_view_load_html(_view, session.Document(), 0);
        _ = g_timeout_add(25, &Tick, 0);
        gtk_widget_show_all(window);
        gtk_main();
        return session.Ready ? 0 : 1;
    }

    [UnmanagedCallersOnly]
    private static int Closing(nint sender, nint evt, nint data) => _session.CanClose() ? 0 : 1;

    [UnmanagedCallersOnly]
    private static void Quit(nint sender, nint data) => gtk_main_quit();

    [UnmanagedCallersOnly]
    private static int Policy(nint view, nint decision, int kind, nint data)
    {
        if (kind == 2) // response
        {
            return 0;
        }

        if (_first && kind == 0)
        {
            _first = false;
            return 0;
        }

        webkit_policy_decision_ignore(decision);
        return 1;
    }

    [UnmanagedCallersOnly]
    private static void Message(nint manager, nint result, nint data)
    {
        var text = jsc_value_to_string(webkit_javascript_result_get_js_value(result));
        try
        {
            _session.Receive(Marshal.PtrToStringUTF8(text));
        }
        finally
        {
            g_free(text);
        }
    }

    [UnmanagedCallersOnly]
    private static int Tick(nint data)
    {
        if (_session.ShouldExit)
        {
            gtk_main_quit();
            return 0;
        }

        if (_session.Poll() is { } js)
        {
            webkit_web_view_evaluate_javascript(_view, js, -1, 0, 0, 0, 0, 0);
        }

        return 1;
    }
}
