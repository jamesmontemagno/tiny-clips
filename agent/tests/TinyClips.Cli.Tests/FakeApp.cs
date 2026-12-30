using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Buffers.Binary;
using System.IO.Compression;

namespace TinyClips.Cli.Tests;

/// <summary>Stands in for the app: implements the protocol and the policy order from docs/agent-integration.md.</summary>
internal sealed class FakeApp : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Socket? _socket;
    private readonly Task _loop;
    private readonly Dictionary<string, (string[] Scopes, int Polls)> _pairings = [];
    private readonly string _directory = Directory.CreateTempSubdirectory("tc-").FullName;

    public Dictionary<string, string[]> Clients { get; } = [];
    public List<JsonObject> Received { get; } = [];
    public bool Enabled { get; init; } = true;
    public bool Approve { get; init; } = true;
    public bool CloseBeforeReply { get; init; }
    public string? ResponseLine { get; init; }
    public Func<CancellationToken, Task>? BeforeReply { get; init; }
    public string Endpoint { get; }
    public Dictionary<string, JsonNode> Replies { get; } = [];
    /// <summary>Commands left out of session.hello, as an older app would.</summary>
    public HashSet<string> Unadvertised { get; } = [];
    /// <summary>studio.export.status polls before an export job ends.</summary>
    public int ExportJobPolls { get; init; } = 2;
    /// <summary>When set, export jobs end failed with this error code instead of succeeded.</summary>
    public string? ExportJobFailure { get; init; }
    private readonly Dictionary<string, (JsonObject Job, int Polls)> _exports = [];

    public FakeApp(string? unixEndpoint = null, bool useNamedPipe = false)
    {
        if (OperatingSystem.IsWindows() || useNamedPipe)
        {
            Endpoint = $@"\\.\pipe\tc-test-{Guid.NewGuid():N}";
            _loop = Task.Run(ServePipesAsync);
        }
        else
        {
            Endpoint = unixEndpoint ?? Path.Combine(_directory, "a.sock");
            Directory.CreateDirectory(Path.GetDirectoryName(Endpoint)!);
            _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _socket.Bind(new UnixDomainSocketEndPoint(Endpoint));
            _socket.Listen();
            _loop = Task.Run(ServeSocketAsync);
        }
    }

    public CliEnvironment Environment(StringWriter output, StringWriter error, string? token = null) => new()
    {
        GetVariable = name => name switch
        {
            "TINYCLIPS_AUTOMATION_ENDPOINT" => Endpoint,
            "TINYCLIPS_AGENT_CONFIG" => ConfigPath,
            "TINYCLIPS_TOKEN" => token,
            _ => null,
        },
        Out = output,
        Error = error,
        PollInterval = TimeSpan.FromMilliseconds(5),
        RequestTimeout = TimeSpan.FromSeconds(10),
    };

    public string ConfigPath => Path.Combine(_directory, "agent.json");

    internal static JsonObject PreviewFixture()
    {
        const string data = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jz1kAAAAASUVORK5CYII=";
        return new JsonObject
        {
            ["path"] = "saved.png", ["mimeType"] = "image/png", ["sourceWidth"] = 1, ["sourceHeight"] = 1,
            ["width"] = 1, ["height"] = 1, ["scaleX"] = 1.0, ["scaleY"] = 1.0, ["downscaled"] = false,
            ["byteLength"] = Convert.FromBase64String(data).Length, ["data"] = data,
        };
    }

    internal static JsonObject LargePreviewFixture()
    {
        const int width = 768, height = 512;
        using var png = new MemoryStream();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        WriteChunk("IHDR", header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[width * 3 + 1];
            var random = new Random(17);
            for (var y = 0; y < height; y++)
            {
                random.NextBytes(row.AsSpan(1));
                zlib.Write(row);
            }
        }
        WriteChunk("IDAT", compressed.ToArray());
        WriteChunk("IEND", []);
        var result = PreviewFixture();
        result["width"] = width;
        result["sourceWidth"] = width;
        result["height"] = height;
        result["sourceHeight"] = height;
        result["byteLength"] = (int)png.Length;
        result["data"] = Convert.ToBase64String(png.ToArray());
        return result;

        void WriteChunk(string type, byte[] data)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            png.Write(number);
            var name = Encoding.ASCII.GetBytes(type);
            png.Write(name);
            png.Write(data);
            uint crc = uint.MaxValue;
            foreach (var bytes in new[] { name, data })
            foreach (var value in bytes)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
            }
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            png.Write(number);
        }
    }

    public static string Decide(Contract contract, bool enabled, string[]? scopes, string command)
    {
        if (command == "session.hello") return "allow";
        if (!enabled) return "automation_disabled";
        if (command is "session.pair" or "session.pairStatus") return "allow";
        if (scopes is null) return "unauthorized";
        var entry = contract.Find(command);
        if (entry is null) return "unknown_command";
        if (!scopes.Contains(entry.Scope) || entry.AdditionalScopes.Any(scope => !scopes.Contains(scope))) return "missing_scope";
        return contract.IsSensitive(entry) ? "approve" : "allow";
    }

    private JsonObject Handle(JsonObject request)
    {
        lock (Received) Received.Add(request);
        var id = request["id"]?.DeepClone();
        var command = request["command"]!.GetValue<string>();
        var parameters = request["params"] as JsonObject ?? [];
        string[]? scopes = null;
        if (request["token"]?.GetValue<string>() is { } token) Clients.TryGetValue(token, out scopes);

        JsonObject Ok(JsonObject result) => new() { ["id"] = id, ["ok"] = true, ["result"] = result };
        JsonObject Fail(string code) => new() { ["id"] = id, ["ok"] = false, ["error"] = new JsonObject { ["code"] = code, ["message"] = code } };

        var decision = Decide(Contract.Current, Enabled, scopes, command);
        if (decision is not ("allow" or "approve")) return Fail(decision);
        if (decision == "approve" && !Approve) return Fail("approval_denied");
        if (Replies.TryGetValue(command, out var reply))
            return new JsonObject { ["id"] = id, ["ok"] = true, ["result"] = reply.DeepClone() };

        switch (command)
        {
            case "session.hello":
                return Ok(new JsonObject
                {
                    ["app"] = "TinyClips", ["version"] = "test", ["build"] = "direct",
                    ["platform"] = Contract.CurrentPlatform ?? "macos", ["protocolVersion"] = 1,
                    ["automationEnabled"] = Enabled,
                    ["commands"] = new JsonArray(Contract.Current.Commands.Where(c => !Unadvertised.Contains(c.Name))
                        .Select(c => (JsonNode)JsonValue.Create(c.Name)).ToArray()),
                    ["features"] = new JsonArray(Discovery.LibraryQueryFeature),
                });
            case "session.pair":
            {
                var pairingId = $"p{_pairings.Count + 1}";
                _pairings[pairingId] = (parameters["scopes"]!.AsArray().Select(s => s!.GetValue<string>()).ToArray(), 0);
                return Ok(new JsonObject { ["pairingId"] = pairingId });
            }
            case "session.pairStatus":
            {
                var pairingId = parameters["pairingId"]!.GetValue<string>();
                var pairing = _pairings[pairingId];
                _pairings[pairingId] = pairing with { Polls = pairing.Polls + 1 };
                if (pairing.Polls < 1) return Ok(new JsonObject { ["status"] = "pending" });
                if (!Approve) return Ok(new JsonObject { ["status"] = "denied" });
                var issued = $"tok-{pairingId}";
                Clients[issued] = pairing.Scopes;
                return Ok(new JsonObject
                {
                    ["status"] = "approved",
                    ["token"] = issued,
                    ["scopes"] = new JsonArray(pairing.Scopes.Select(s => (JsonNode)s).ToArray()),
                });
            }
            case "capture.screenshot":
                return Ok(new JsonObject { ["path"] = $"/tmp/shot-{parameters["mode"]?.GetValue<string>() ?? "screen"}.png" });
            case "editor.closeAll":
                return Ok(JsonNode.Parse("""
                    {"closed":["clean"],"remaining":[{"id":"dirty","path":"/tmp/dirty.png","canCloseSafely":false,"reason":"unsavedChanges"}]}
                    """)!.AsObject());
            case "studio.export.start":
                lock (_exports)
                {
                    if (_exports.Values.Any(entry => entry.Job["state"]!.GetValue<string>() == "running")) return Fail("busy");
                    var job = new JsonObject
                    {
                        ["jobId"] = $"job{_exports.Count + 1}", ["projectId"] = parameters["projectId"]?.DeepClone(),
                        ["outputPath"] = parameters["outputPath"]?.DeepClone(), ["state"] = "running",
                        ["progress"] = 0.0, ["cancelRequested"] = false,
                    };
                    _exports[job["jobId"]!.GetValue<string>()] = (job, 0);
                    return Ok((JsonObject)job.DeepClone());
                }
            case "studio.export.status":
            case "studio.export.cancel":
                lock (_exports)
                {
                    if (!_exports.TryGetValue(parameters["jobId"]!.GetValue<string>(), out var entry)) return Fail("not_found");
                    var job = entry.Job;
                    if (job["state"]!.GetValue<string>() == "running")
                    {
                        if (command == "studio.export.cancel") job["cancelRequested"] = true;
                        else if (job["cancelRequested"]!.GetValue<bool>()) job["state"] = "cancelled";
                        else if (++entry.Polls >= ExportJobPolls)
                        {
                            if (ExportJobFailure is { } failure)
                            {
                                job["state"] = "failed";
                                job["error"] = new JsonObject { ["code"] = failure, ["message"] = failure };
                            }
                            else
                            {
                                job["state"] = "succeeded";
                                job["progress"] = 1.0;
                                job["result"] = new JsonObject { ["path"] = job["outputPath"]?.DeepClone(), ["format"] = "mp4" };
                            }
                        }
                        else job["progress"] = (double)entry.Polls / ExportJobPolls;
                        _exports[job["jobId"]!.GetValue<string>()] = entry;
                    }
                    return Ok((JsonObject)job.DeepClone());
                }
            default:
                return Ok(new JsonObject { ["command"] = command, ["params"] = parameters.DeepClone() });
        }
    }

    private async Task ServeSocketAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try { client = await _socket!.AcceptAsync(_stop.Token); }
            catch (Exception) { return; }
            _ = ServeStreamAsync(new NetworkStream(client, ownsSocket: true));
        }
    }

    private async Task ServePipesAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var name = Endpoint[@"\\.\pipe\".Length..];
            var pipe = OperatingSystem.IsWindows()
                ? CreateWindowsPipe(name)
                : new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try { await pipe.WaitForConnectionAsync(_stop.Token); }
            catch (Exception) { await pipe.DisposeAsync(); return; }
            _ = ServeStreamAsync(pipe);
        }
    }

    [SupportedOSPlatform("windows")]
    private static NamedPipeServerStream CreateWindowsPipe(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("The current user has no SID.");
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private async Task ServeStreamAsync(Stream stream)
    {
        await using (stream)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            try
            {
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    var response = Handle(JsonNode.Parse(line)!.AsObject());
                    if (CloseBeforeReply) return;
                    if (BeforeReply is not null) await BeforeReply(_stop.Token);
                    await stream.WriteAsync(Encoding.UTF8.GetBytes((ResponseLine ?? response.ToJsonString()) + "\n"), _stop.Token);
                    await stream.FlushAsync(_stop.Token);
                }
            }
            catch (Exception) when (_stop.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _socket?.Dispose();
        try { await _loop; } catch { }
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }
}
