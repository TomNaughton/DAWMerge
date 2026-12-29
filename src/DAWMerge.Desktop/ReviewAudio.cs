using System.Text.Json;
using DAWMerge.Core.Config;
using DAWMerge.Core.Model;
using DAWMerge.Core.State;
using DAWMerge.Engine;
using DAWMerge.Native.Io;

namespace DAWMerge.Desktop;

/// <summary>Bind verification and clip playback to the last review saved by this window.</summary>
internal sealed class ReviewAudio(string root, string stateDirectory, StateId id)
{
    private readonly Dictionary<string, ContentHash> _clips = new(StringComparer.Ordinal);

    internal object Verify(MergeRunResult run, CancellationToken token)
    {
        _clips.Clear();
        var store = new MergeStateStore(stateDirectory);
        var version = ContentHash.Of(File.ReadAllBytes(store.StatePath(id)));
        var state = store.Load(id);
        var inputs = store.ReadInputs(id);
        if (state.Id != id || !run.IsClean || !run.SelfCheckPassed ||
            state.FinalMergedHash != ContentHash.Of(run.MergedBytes) ||
            state.Sides != new SideFingerprints(ContentHash.Of(inputs.Base), ContentHash.Of(inputs.Ours), ContentHash.Of(inputs.Theirs)))
        {
            throw new InvalidOperationException("The snapshot needs review before audio verification.");
        }

        var config = ConfigLoader.Load(root, [], ConfigLoader.ProcessEnvironment()).Config;
        var service = new VerificationService(root, stateDirectory)
        {
            SnippetWritten = file => _clips[file.File] = ContentHash.Of(file.WavBytes),
        };
        var result = service.Verify(new VerifyRequest(id, state, run.Result, inputs.Base, inputs.Ours, inputs.Theirs,
            run.MergedBytes, state.ProjectPath, config, SaveState: false, WriteReport: true, NowUtc: state.CreatedAtUtc), token);
        var scopes = new List<object>();
        foreach (var row in result.Scopes)
        {
            var playable = new List<string>();
            foreach (var side in new[] { "base", "ours", "theirs", "merged" })
            {
                var name = row.Scope.ScopeId + "-" + side + ".wav";
                if (_clips.ContainsKey(name))
                {
                    playable.Add(side);
                }
            }

            scopes.Add(new
            {
                row.Scope.ScopeId, row.Scope.TrackLabel, row.Scope.ConflictId, row.Scope.StartSeconds, row.Scope.EndSeconds,
                tracks = row.Scope.TrackIds.Select(t => t.ToString()), playable, row.Trusted, row.Source,
                classification = row.Classification.ToString(), row.Reasons,
            });
        }

        token.ThrowIfCancellationRequested();
        if (version != ContentHash.Of(File.ReadAllBytes(store.StatePath(id))))
        {
            throw new IOException("The saved review changed during verification. Reopen it.");
        }

        store.Save(state with { Verification = result.ToSummary() });
        return new
        {
            verdict = result.Verdict.ToString(), result.Notes, result.ReportPath, scopes,
            findings = result.Findings.Select(f => f.Message),
            revisions = new { original = state.Sides.Base, ours = state.Sides.Ours, theirs = state.Sides.Theirs, merged = state.FinalMergedHash },
            project = state.ProjectPath,
        };
    }

    private string ClipPath(string name) => PathSafety.EnsureUnder(Path.Combine(stateDirectory, id.Value, "snippets"), name);

    internal byte[] Clip(JsonElement message)
    {
        var name = message.GetProperty("name").GetString()!;
        if (!_clips.TryGetValue(name, out var expected))
        {
            throw new InvalidOperationException("No clip is available for this revision.");
        }

        var bytes = File.ReadAllBytes(ClipPath(name));
        if (ContentHash.Of(bytes) != expected)
        {
            throw new InvalidOperationException("The clip changed. Run verification again.");
        }

        return bytes;
    }
}
