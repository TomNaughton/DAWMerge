using ConflictResolutionEngine.Vcs.Perforce;

namespace ConflictResolutionEngine.Tests.Vcs;

public sealed class P4ResolveParserTests
{
    [Fact]
    public void Parse_UntaggedSimpleConflict_ReadsDepotTheirsAndRevision()
    {
        var preview = P4ResolveParser.Parse("//depot/song.als#3 - vs //depot/song.als#2\n");

        Assert.NotNull(preview);
        Assert.Equal("//depot/song.als", preview.DepotFile);
        Assert.Equal("//depot/song.als", preview.ClientFile);
        Assert.Equal("//depot/song.als", preview.TheirsDepotPath);
        Assert.Equal("2", preview.TheirsRevision);
        Assert.Equal("vs", preview.Op);
    }

    [Fact]
    public void Parse_UntaggedIntegration_ReadsOpAndTheirs()
    {
        var preview = P4ResolveParser.Parse("//depot/song.als#3 - integrate from //depot/other.als#7\n");

        Assert.NotNull(preview);
        Assert.Equal("integrate", preview.Op);
        Assert.Equal("//depot/other.als", preview.TheirsDepotPath);
        Assert.Equal("7", preview.TheirsRevision);
    }

    [Fact]
    public void Parse_TaggedPreview_ReadsClientFileAndBaseHints()
    {
        const string text =
            "... clientFile C:\\work\\song.als\n"
            + "... depotFile //depot/song.als\n"
            + "... theirsFile //depot/song.als\n"
            + "... theirsRev 4\n"
            + "... op vs\n"
            + "... baseRev 1\n"
            + "... baseChange 12\n";

        var preview = P4ResolveParser.Parse(text);

        Assert.NotNull(preview);
        Assert.Equal("C:\\work\\song.als", preview.ClientFile);
        Assert.Equal("//depot/song.als", preview.DepotFile);
        Assert.Equal("4", preview.TheirsRevision);
        Assert.Equal("1", preview.BaseRevision);
        Assert.Equal("12", preview.BaseChange);
    }

    [Fact]
    public void Parse_AlreadyResolvedOrEmpty_ReturnsNull()
    {
        Assert.Null(P4ResolveParser.Parse(string.Empty));
        Assert.Null(P4ResolveParser.Parse("   \n"));
        Assert.Null(P4ResolveParser.Parse("All revision(s) already integrated.\n"));
        Assert.Empty(P4ResolveParser.ParseAll("no resolve output"));
    }

    [Fact]
    public void ParseRevision_ReadsFirstHashRevision()
    {
        Assert.Equal("2", P4ResolveParser.ParseRevision("//depot/song.als#2 change 12 by user@client (text)\n"));
        Assert.Equal("9", P4ResolveParser.ParseRevision("C:\\work\\song.als#9 change 12 by user@client (text)\n"));
        Assert.Null(P4ResolveParser.ParseRevision("no revision here"));
    }
}
