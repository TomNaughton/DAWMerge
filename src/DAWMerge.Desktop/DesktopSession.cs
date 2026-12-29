using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DAWMerge.Native.Io;

namespace DAWMerge.Desktop;

/// <summary>Owns exactly one window and its review. Called from the platform UI thread.</summary>
internal sealed class DesktopSession : IDisposable
{
    private readonly string _capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly Workspace _workspace;
    private readonly DirectoryInfo? _fixture;
    private CancellationTokenSource? _operation;
    private Task<string>? _pending;
    private bool _dirty;
    private bool _closing;
    private bool _prompt;

    public DesktopSession(bool check)
    {
        _fixture = check ? Directory.CreateTempSubdirectory("dawmerge-window-") : null;
        _workspace = new Workspace(_fixture?.FullName);
    }

    public bool Ready { get; private set; }
    public bool ShouldExit => (_fixture is not null && Ready) || _closing;

    public bool CanClose()
    {
        _prompt = !ShouldExit && (_dirty || _pending is not null);
        return !_prompt;
    }

    public void Trace(string step)
    {
        if (_fixture is not null)
        {
            Console.Error.WriteLine(step);
        }
    }

    private static string Read(string name)
    {
        using var stream = typeof(DesktopSession).Assembly.GetManifestResourceStream("ui/" + name)
            ?? throw new InvalidDataException(name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public string Document()
    {
        var html = Read("index.html");
        var script = new StringBuilder();
        foreach (var file in new[] { "app.js", "workspace.js", "tools.js", "audio.js", "evidence.js" })
        {
            var tag = $"<script defer src=\"{file}\"></script>";
            html = html.Replace(tag, "", StringComparison.Ordinal);
            script.AppendLine(Read(file));
        }

        if (_fixture is not null)
        {
            var paths = new List<string>();
            foreach (var volume in new[] { "0.75", "0.2", "0.3" })
            {
                var path = Path.Combine(_fixture.FullName, "Drums " + volume + ".rpp");
                AtomicFile.WriteNewBytes(path, Encoding.UTF8.GetBytes(
                    "<REAPER_PROJECT 0.1 \"7.0/win64\" 1700000000\n  <TRACK {00000000-0000-0000-0000-000000000001}\n" +
                    "    NAME \"Drums\"\n    VOLPAN " + volume + " -0.25 1 -1\n  >\n>\n"));
                paths.Add(path);
            }

            script.Append("const samplePaths=").Append(JsonSerializer.Serialize(paths)).AppendLine(";");
            script.AppendLine(Read("qualification.js"));
        }

        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var restrictions = $"default-src 'none'; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'; base-uri 'none'; form-action 'none'";
        return html.Replace("<link rel=\"stylesheet\" href=\"style.css\">",
                $"<meta http-equiv=\"Content-Security-Policy\" content=\"{restrictions}\"><style nonce=\"{nonce}\">{Read("style.css")}</style>",
                StringComparison.Ordinal)
            .Replace("</body>", $"<script nonce=\"{nonce}\">(()=>{{const capability='{_capability}';\n{script}\n}})();</script></body>", StringComparison.Ordinal);
    }

    public void Receive(string? payload)
    {
        // Other documents, frames and dropped files never receive the per-window capability.
        if (payload is null || !payload.StartsWith(_capability, StringComparison.Ordinal))
        {
            return;
        }

        var json = payload.AsMemory(_capability.Length);
        if (_fixture is not null && json.Span.StartsWith("{\"action\":\"checkFailed\","))
        {
            Trace(json.ToString());
            _closing = true;
            return;
        }

        switch (json.Span)
        {
            case "{\"action\":\"dirty\"}":
                _dirty = true;
                return;
            case "{\"action\":\"clean\"}":
                _dirty = false;
                return;
            case "{\"action\":\"close\"}":
                _closing = _pending is null;
                return;
        }

        if (json.Span.SequenceEqual("{\"action\":\"ready\"}"))
        {
            Ready = true;
            return;
        }

        if (json.Span.SequenceEqual("{\"action\":\"cancel\"}"))
        {
            _operation?.Cancel();
            return;
        }

        if (_pending is not null)
        {
            return;
        }

        _operation = new CancellationTokenSource();
        var token = _operation.Token;
        _pending = Task.Run(async () =>
        {
            try
            {
                if (json.Length > 32 * 1024 * 1024)
                {
                    throw new InvalidDataException("Request too large. Select a shorter range.");
                }

                using var document = JsonDocument.Parse(json);
                var data = await _workspace.HandleAsync(document.RootElement, token).ConfigureAwait(false);
                return JsonSerializer.Serialize(new { data }, JsonSerializerOptions.Web);
            }
            catch (OperationCanceledException)
            {
                return JsonSerializer.Serialize(new { error = "Canceled. Refresh the workspace before retrying external operations." });
            }
            catch (Exception ex)
            {
                return JsonSerializer.Serialize(new { error = ex.Message });
            }
        }, CancellationToken.None);
    }

    public string? Poll()
    {
        if (_prompt)
        {
            _prompt = false;
            return "window.requestClose?.()";
        }

        if (_pending is not { IsCompletedSuccessfully: true })
        {
            return null;
        }

        var result = _pending.Result;
        _pending = null;
        _operation?.Dispose();
        _operation = null;
        return $"window['receive{_capability}']?.({result})";
    }

    public void Dispose()
    {
        _operation?.Cancel();
        _pending?.GetAwaiter().GetResult();
        _operation?.Dispose();
        _fixture?.Delete(recursive: true);
    }
}
