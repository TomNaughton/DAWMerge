using System.Globalization;
using System.Text.Json;
using ConflictResolutionEngine.Core.Json;

namespace ConflictResolutionEngine.Core.State;

/// <summary>Input blob set stored alongside a merge state for later <c>resolve --apply</c> runs.</summary>
public sealed record MergeStateInputs(byte[] Base, byte[] Ours, byte[] Theirs);

/// <summary>
/// Filesystem store of merge states under an explicit state directory:
/// <c>&lt;stateDir&gt;/&lt;id&gt;/state.json</c> and <c>&lt;stateDir&gt;/&lt;id&gt;/inputs/{base,ours,theirs}.bin</c>.
/// </summary>
public sealed class MergeStateStore
{
    public MergeStateStore(string stateDirectory)
    {
        if (string.IsNullOrWhiteSpace(stateDirectory))
        {
            throw new ArgumentException("State directory must not be empty.", nameof(stateDirectory));
        }

        StateDirectory = Path.GetFullPath(stateDirectory);
    }

    public string StateDirectory { get; }

    public string StateDirectoryFor(StateId id)
    {
        return Path.Combine(StateDirectory, id.Value);
    }

    public string StatePath(StateId id)
    {
        return Path.Combine(StateDirectoryFor(id), "state.json");
    }

    public void Save(MergeState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrEmpty(state.Id.Value))
        {
            throw new ArgumentException("Merge state id is required.", nameof(state));
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, DawmergeJsonContext.Default.MergeState);
        WriteAtomic(StatePath(state.Id), bytes);
    }

    public MergeState Load(StateId id)
    {
        return TryLoad(id, out var state) && state is not null
            ? state
            : throw new FileNotFoundException($"Merge state '{id}' was not found at '{StatePath(id)}'.", StatePath(id));
    }

    public bool TryLoad(StateId id, out MergeState? state)
    {
        state = null;
        if (string.IsNullOrEmpty(id.Value))
        {
            return false;
        }

        var path = StatePath(id);
        if (!File.Exists(path))
        {
            return false;
        }

        var bytes = File.ReadAllBytes(path);
        state = JsonSerializer.Deserialize(bytes, DawmergeJsonContext.Default.MergeState);
        return state is not null;
    }
    /// <summary>All loadable states, newest first (created-at descending, then id descending).</summary>
    public IReadOnlyList<MergeState> List()
    {
        if (!Directory.Exists(StateDirectory))
        {
            return [];
        }

        var states = new List<MergeState>();
        foreach (var directory in Directory.EnumerateDirectories(StateDirectory))
        {
            var statePath = Path.Combine(directory, "state.json");
            if (!File.Exists(statePath))
            {
                continue;
            }

            try
            {
                var state = JsonSerializer.Deserialize(File.ReadAllBytes(statePath), DawmergeJsonContext.Default.MergeState);
                if (state is not null)
                {
                    states.Add(state);
                }
            }
            catch (JsonException)
            {
                // An unreadable state file is skipped; List must not fail the whole repository.
            }
            catch (IOException)
            {
                // Transient or partial state directories are ignored for the same reason.
            }
        }

        states.Sort(static (left, right) =>
        {
            var byTime = right.CreatedAtUtc.CompareTo(left.CreatedAtUtc);
            return byTime != 0 ? byTime : string.CompareOrdinal(right.Id.Value, left.Id.Value);
        });
        return states.ToArray();
    }

    public MergeState? FindLatest(string projectPath)
    {
        ArgumentNullException.ThrowIfNull(projectPath);
        var normalized = NormalizePath(projectPath);
        foreach (var state in List())
        {
            if (string.Equals(NormalizePath(state.ProjectPath), normalized, StringComparison.Ordinal))
            {
                return state;
            }
        }

        return null;
    }

    public void Delete(StateId id)
    {
        var directory = StateDirectoryFor(id);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public void SaveInputs(StateId id, byte[] baseBytes, byte[] oursBytes, byte[] theirsBytes)
    {
        ArgumentNullException.ThrowIfNull(baseBytes);
        ArgumentNullException.ThrowIfNull(oursBytes);
        ArgumentNullException.ThrowIfNull(theirsBytes);
        var inputsDirectory = Path.Combine(StateDirectoryFor(id), "inputs");
        WriteAtomic(Path.Combine(inputsDirectory, "base.bin"), baseBytes);
        WriteAtomic(Path.Combine(inputsDirectory, "ours.bin"), oursBytes);
        WriteAtomic(Path.Combine(inputsDirectory, "theirs.bin"), theirsBytes);
    }

    public MergeStateInputs ReadInputs(StateId id)
    {
        var inputsDirectory = Path.Combine(StateDirectoryFor(id), "inputs");
        return new MergeStateInputs(
            ReadInput(Path.Combine(inputsDirectory, "base.bin"), id),
            ReadInput(Path.Combine(inputsDirectory, "ours.bin"), id),
            ReadInput(Path.Combine(inputsDirectory, "theirs.bin"), id));
    }

    private static byte[] ReadInput(string path, StateId id)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Stored merge inputs for state '{id}' are missing: '{path}'.", path);
        }

        return File.ReadAllBytes(path);
    }

    private static string NormalizePath(string path)
    {
        return path.Replace('\\', '/');
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException($"Path '{path}' has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(
            directory,
            string.Create(CultureInfo.InvariantCulture, $".{Path.GetFileName(path)}.dawmerge.tmp.{Guid.NewGuid():N}"));
        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
