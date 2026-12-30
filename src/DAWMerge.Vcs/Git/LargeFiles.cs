using System.Globalization;
using System.Text;
using DAWMerge.Core.Model;
using DAWMerge.Native.Io;

namespace DAWMerge.Vcs.Git;

/// <summary>Resolve canonical LFS pointers offline. Only the installed LFS client populates its cache.</summary>
public static class LargeFiles
{
    public static bool IsPointer(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith("version https://git-lfs.github.com/spec/v1"u8);

    public static (string Hash, long Size) Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var fields = Encoding.ASCII.GetString(bytes).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if (!IsPointer(bytes) || fields.Length != 3 || fields[0] != "version https://git-lfs.github.com/spec/v1"
            || !fields[1].StartsWith("oid sha256:", StringComparison.Ordinal) || fields[1].Length != 75
            || !fields[1].AsSpan(11).ContainsOnlyHexDigits()
            || !fields[2].StartsWith("size ", StringComparison.Ordinal)
            || !long.TryParse(fields[2].AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
        {
            throw new InvalidDataException("Invalid or extended LFS pointer. Materialize the revision before merging.");
        }

        return (fields[1][11..], size);
    }

    private static bool ContainsOnlyHexDigits(this ReadOnlySpan<char> input)
    {
        foreach (var c in input)
        {
            if (!char.IsAsciiHexDigitLower(c))
            {
                return false;
            }
        }

        return true;
    }

    public static string MediaDirectory(string root, CancellationToken token)
    {
        var env = new GitProcess().RunAsync(["lfs", "env"], root, token).GetAwaiter().GetResult();
        var line = env.StdOut.Split('\n').FirstOrDefault(s => s.StartsWith("LocalMediaDir=", StringComparison.Ordinal));
        if (!env.Succeeded || line is null || !Path.IsPathFullyQualified(line[14..].TrimEnd('\r')))
        {
            throw new IOException("Git LFS is unavailable. Check the installation and repository.");
        }

        return line[14..].TrimEnd('\r');
    }

    public static byte[] Materialize(string root, byte[] bytes, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (!IsPointer(bytes))
        {
            return bytes;
        }

        var (hash, size) = Parse(bytes);
        var media = MediaDirectory(root, token);
        var file = PathSafety.EnsureUnder(media, Path.Combine(hash[..2], hash[2..4], hash));
        if (!File.Exists(file))
        {
            throw new IOException($"Missing LFS object {hash}. Fetch the missing revisions in Version control and retry.");
        }

        var content = File.ReadAllBytes(file);
        if (content.LongLength != size || ContentHash.Of(content).ToString() != hash)
        {
            throw new InvalidDataException($"The LFS cache entry {hash} does not match its pointer.");
        }

        return content;
    }

    internal static byte[] Store(string root, string relativePath, byte[] content, CancellationToken token)
    {
        var output = new GitProcess().RunBytesAsync(["lfs", "clean", "--", relativePath],
            root, 60000, content, token).GetAwaiter().GetResult();
        if (!output.Succeeded || Parse(output.StdOut).Hash != ContentHash.Of(content).ToString()
            || !Materialize(root, output.StdOut, token).AsSpan().SequenceEqual(content))
        {
            throw new IOException("Git LFS could not store the merged content.");
        }

        return output.StdOut;
    }
}
