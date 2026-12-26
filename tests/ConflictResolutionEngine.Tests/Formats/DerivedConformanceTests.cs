using ConflictResolutionEngine.Formats;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Formats.DawProject;
using ConflictResolutionEngine.Formats.Reaper;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Formats;

/// <summary>Runs the shared conformance suite for the Ableton ALS adapter.</summary>
public sealed class AlsConformanceTests : FormatAdapterConformanceTests
{
    protected override IAdapterTestFixture CreateFixture()
    {
        return new AlsAdapterTestFixture();
    }
}

/// <summary>Runs the shared conformance suite for the REAPER RPP adapter.</summary>
public sealed class RppConformanceTests : FormatAdapterConformanceTests
{
    protected override IAdapterTestFixture CreateFixture()
    {
        return new RppAdapterTestFixture();
    }
}

/// <summary>Runs the shared conformance suite for the DAWproject adapter.</summary>
public sealed class DawProjectConformanceTests : FormatAdapterConformanceTests
{
    protected override IAdapterTestFixture CreateFixture()
    {
        return new DawProjectAdapterTestFixture();
    }
}

/// <summary>Cross-adapter registry and capability assertions.</summary>
public sealed class DerivedConformanceTests
{
    [Fact]
    public void AdapterRegistry_CreateDefault_ResolvesAlsRppAndDawproject()
    {
        var registry = AdapterRegistry.CreateDefault();
        var als = AlsFixtureBuilder.Create().BuildBytes();
        var rpp = RppFixtureBuilder.CreateRich().BuildBytes();
        var dawproject = DawProjectFixtureBuilder.CreateRich().BuildBytes();

        var alsAdapter = registry.Resolve(als, "project.als");
        Assert.NotNull(alsAdapter);
        Assert.IsType<AbletonAlsAdapter>(alsAdapter);
        Assert.Equal("ableton.als", alsAdapter!.FormatId);
        Assert.Same(alsAdapter, registry.ResolveByFormatId("ableton.als"));

        var rppAdapter = registry.Resolve(rpp, "project.rpp");
        Assert.NotNull(rppAdapter);
        Assert.IsType<ReaperRppAdapter>(rppAdapter);
        Assert.Equal("reaper.rpp", rppAdapter!.FormatId);
        Assert.Same(rppAdapter, registry.ResolveByFormatId("reaper.rpp"));

        var dpAdapter = registry.Resolve(dawproject, "project.dawproject");
        Assert.NotNull(dpAdapter);
        Assert.IsType<DawProjectAdapter>(dpAdapter);
        Assert.Equal("dawproject", dpAdapter!.FormatId);
        Assert.Same(dpAdapter, registry.ResolveByFormatId("dawproject"));

        Assert.Null(registry.ResolveByFormatId("unknown.format"));
        Assert.Null(registry.Resolve("not a project"u8, "project.dawproject"));
    }

    [Fact]
    public void ConformanceFixtures_ExposeDistinctExplicitCapabilities()
    {
        var fixtures = new IAdapterTestFixture[]
        {
            new AlsAdapterTestFixture(),
            new RppAdapterTestFixture(),
            new DawProjectAdapterTestFixture(),
        };

        Assert.Equal(["ableton.als", "reaper.rpp", "dawproject"], fixtures.Select(fixture => fixture.Name));
        Assert.All(fixtures, fixture => Assert.True(fixture.SupportsMidiNotes));
        Assert.All(fixtures, fixture => Assert.True(fixture.SupportsPluginState));
        Assert.All(fixtures, fixture => Assert.True(fixture.SupportsNativeReorder));
        Assert.False(fixtures[0].SupportsPreview);
        Assert.True(fixtures[1].SupportsPreview);
        Assert.True(fixtures[2].SupportsPreview);
    }
}
