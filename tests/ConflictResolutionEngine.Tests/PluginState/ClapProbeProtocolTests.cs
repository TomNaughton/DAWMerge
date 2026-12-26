using ConflictResolutionEngine.PluginState.Clap;

namespace ConflictResolutionEngine.Tests.PluginState;

public sealed class ClapProbeProtocolTests
{
    [Fact]
    public void Request_RoundTripsThroughJson()
    {
        var request = new ClapProbeRequestDocument(
            ClapProbeProtocol.SchemaVersion,
            "plugins/test.clap",
            "plugins",
            "com.dawmerge.clap-test-plugin",
            15000,
            [
                new ClapProbeOperationDocument(ClapProbeProtocol.OpInspect, StatePath: "state-in.bin"),
                new ClapProbeOperationDocument(
                    ClapProbeProtocol.OpResynthesize,
                    BaseStatePath: "base-in.bin",
                    Edits: [new ClapProbeParameterEdit("0", 0.75), new ClapProbeParameterEdit("1", 2.0)],
                    OutputStatePath: "state-out.bin"),
                new ClapProbeOperationDocument(
                    ClapProbeProtocol.OpRender,
                    StatePath: "render-in.bin",
                    Stimulus: "effect",
                    Seconds: 2.0,
                    SampleRate: 48000,
                    OutputAudioPath: "audio-out.f32"),
            ]);

        var json = ClapProbeProtocol.SerializeRequest(request);
        var parsed = ClapProbeProtocol.ParseRequest(json);

        Assert.Equal(ClapProbeProtocol.SchemaVersion, parsed.SchemaVersion);
        Assert.Equal(request.PluginPath, parsed.PluginPath);
        Assert.Equal(request.AllowedRoot, parsed.AllowedRoot);
        Assert.Equal(request.PluginId, parsed.PluginId);
        Assert.Equal(request.TimeoutMs, parsed.TimeoutMs);
        Assert.Equal(3, parsed.Operations.Count);

        var inspect = parsed.Operations[0];
        Assert.Equal(ClapProbeProtocol.OpInspect, inspect.Op);
        Assert.Equal("state-in.bin", inspect.StatePath);

        var resynthesize = parsed.Operations[1];
        Assert.Equal(ClapProbeProtocol.OpResynthesize, resynthesize.Op);
        Assert.Equal("base-in.bin", resynthesize.BaseStatePath);
        Assert.Equal("state-out.bin", resynthesize.OutputStatePath);
        Assert.NotNull(resynthesize.Edits);
        Assert.Equal(2, resynthesize.Edits!.Count);
        Assert.Equal(new ClapProbeParameterEdit("0", 0.75), resynthesize.Edits[0]);
        Assert.Equal(new ClapProbeParameterEdit("1", 2.0), resynthesize.Edits[1]);

        var render = parsed.Operations[2];
        Assert.Equal(ClapProbeProtocol.OpRender, render.Op);
        Assert.Equal("render-in.bin", render.StatePath);
        Assert.Equal("effect", render.Stimulus);
        Assert.Equal(2.0, render.Seconds);
        Assert.Equal(48000, render.SampleRate);
        Assert.Equal("audio-out.f32", render.OutputAudioPath);
    }

    [Fact]
    public void Response_RoundTripsThroughJson()
    {
        var response = new ClapProbeResponseDocument(
            true,
            [
                new ClapProbeResultDocument(
                    ClapProbeProtocol.OpInspect,
                    Params:
                    [
                        new ClapProbeParameterDocument("0", "", "gain", 0.5, "0.50", []),
                        new ClapProbeParameterDocument("1", "module", "tone", 2.0, "Saw", ["stepped"]),
                    ]),
                new ClapProbeResultDocument(
                    ClapProbeProtocol.OpResynthesize,
                    ReloadParams: [new ClapProbeParameterDocument("0", "", "gain", 0.75, "0.75", [])]),
            ]);

        var json = ClapProbeProtocol.SerializeResponse(response);
        var parsed = ClapProbeProtocol.ParseResponse(json);

        Assert.True(parsed.Ok);
        Assert.Null(parsed.Error);
        Assert.Equal(2, parsed.Results.Count);

        var inspect = parsed.Results[0];
        Assert.Equal(ClapProbeProtocol.OpInspect, inspect.Op);
        Assert.NotNull(inspect.Params);
        Assert.Equal(2, inspect.Params!.Count);
        Assert.Equal("gain", inspect.Params[0].Name);
        Assert.Equal(0.5, inspect.Params[0].Value);
        Assert.Equal("0.50", inspect.Params[0].Display);
        Assert.Empty(inspect.Params[0].Flags);
        Assert.Equal("module", inspect.Params[1].Module);
        Assert.Equal(["stepped"], inspect.Params[1].Flags);

        var resynthesize = parsed.Results[1];
        Assert.Equal(ClapProbeProtocol.OpResynthesize, resynthesize.Op);
        Assert.Null(resynthesize.Params);
        Assert.NotNull(resynthesize.ReloadParams);
        Assert.Equal(0.75, Assert.Single(resynthesize.ReloadParams!).Value);
    }

    [Fact]
    public void ErrorResponse_RoundTripsWithCodeAndMessage()
    {
        var response = new ClapProbeResponseDocument(
            false,
            [],
            new ClapProbeErrorDocument(ClapProbeProtocol.LoadFailed, "bad state"));

        var parsed = ClapProbeProtocol.ParseResponse(ClapProbeProtocol.SerializeResponse(response));

        Assert.False(parsed.Ok);
        Assert.Empty(parsed.Results);
        Assert.NotNull(parsed.Error);
        Assert.Equal(ClapProbeProtocol.LoadFailed, parsed.Error!.Code);
        Assert.Equal("bad state", parsed.Error.Message);
    }

    [Fact]
    public void ParseRequest_UnknownOperation_IsRejectedWithUnsupported()
    {
        const string Json = """
            {
              "schemaVersion": 1,
              "pluginPath": "plugins/test.clap",
              "allowedRoot": "plugins",
              "timeoutMs": 1000,
              "operations": [ { "op": "frobnicate", "statePath": "x.bin" } ]
            }
            """;

        var exception = Assert.Throws<ClapProbeException>(() => ClapProbeProtocol.ParseRequest(Json));

        Assert.Equal(ClapProbeProtocol.Unsupported, exception.Code);
        Assert.Contains("frobnicate", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseRequest_UnsupportedSchemaVersion_IsRejected()
    {
        const string Json = """
            {
              "schemaVersion": 2,
              "pluginPath": "plugins/test.clap",
              "allowedRoot": "plugins",
              "timeoutMs": 1000,
              "operations": []
            }
            """;

        var exception = Assert.Throws<ClapProbeException>(() => ClapProbeProtocol.ParseRequest(Json));

        Assert.Equal(ClapProbeProtocol.Unsupported, exception.Code);
        Assert.Contains("schema version", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseRequest_MissingOperationField_IsRejected()
    {
        const string Json = """
            {
              "schemaVersion": 1,
              "pluginPath": "plugins/test.clap",
              "allowedRoot": "plugins",
              "timeoutMs": 1000,
              "operations": [ { "op": "inspect" } ]
            }
            """;

        var exception = Assert.Throws<ClapProbeException>(() => ClapProbeProtocol.ParseRequest(Json));

        Assert.Equal(ClapProbeProtocol.Unsupported, exception.Code);
        Assert.Contains("statePath", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Introspector_MapsErrorResponseToFailureCode()
    {
        var client = new StubProbeClient(ClapProbeResponse.Failure(ClapProbeProtocol.LoadFailed, "rejected"));
        var target = new ClapProbeTarget("plugins/test.clap", "plugins", null, 1000);

        var result = ClapProbeIntrospector.Inspect(
            client,
            target,
            ClapTestPluginState.Create(),
            TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.Empty(result.Parameters);
        Assert.Equal(ClapProbeProtocol.LoadFailed, result.ErrorCode);
        Assert.Equal("rejected", result.ErrorMessage);
        Assert.Equal(ClapProbeProtocol.OpInspect, Assert.Single(client.Requests).Operations[0].Op);
    }

    private sealed class StubProbeClient : IClapProbeClient
    {
        private readonly ClapProbeResponse _response;

        public StubProbeClient(ClapProbeResponse response)
        {
            _response = response;
        }

        public List<ClapProbeRequest> Requests { get; } = [];

        public ClapProbeResponse Invoke(ClapProbeRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return _response;
        }
    }
}
