using System.Text.Json;
using Haayaa.Core.Bridge;
using Haayaa.Core.Permissions;

namespace Haayaa.Core.Tests;

public class BridgeRouterTests
{
    private sealed class FakeContext : IBridgeContext
    {
        public HashSet<string> Granted { get; } = new();

        public string InstanceId => "inst1";

        public string WidgetId => "test.widget";

        public bool HasPermission(string permission) => Granted.Contains(permission);

        public void PostEvent(string name, object? data)
        {
        }
    }

    private readonly BridgeRouter _router = new();
    private readonly FakeContext _context = new();
    private int _systemCalls;

    public BridgeRouterTests()
    {
        _router.Register("system.get", WidgetPermissions.SystemRead, (_, _) =>
        {
            _systemCalls++;
            return Task.FromResult<object?>(new { cpu = new { usage = 12.5 } });
        });
        _router.Register("echo", null, (_, p) => Task.FromResult<object?>(p.ValueKind == JsonValueKind.Undefined ? null : p.GetProperty("text").GetString()));
        _router.Register("quota", null, (_, _) => throw new BridgeException(BridgeErrors.QuotaExceeded, "plein"));
        _router.Register("crash", null, (_, _) => throw new InvalidOperationException("secret interne"));
    }

    private async Task<JsonElement> Call(string json)
    {
        var response = await _router.HandleAsync(_context, json);
        Assert.NotNull(response);
        return JsonDocument.Parse(response!).RootElement;
    }

    private static string? ErrorCode(JsonElement r) =>
        r.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;

    [Fact]
    public async Task MethodWithoutPermission_IsDenied_AndHandlerNotCalled()
    {
        string? denied = null;
        _router.PermissionDenied += (_, method, _) => denied = method;

        var r = await Call("""{"id":1,"method":"system.get"}""");
        Assert.Equal(1, r.GetProperty("id").GetInt64());
        Assert.Equal(BridgeErrors.PermissionDenied, ErrorCode(r));
        Assert.Equal(0, _systemCalls);
        Assert.Equal("system.get", denied);
    }

    [Fact]
    public async Task MethodWithPermission_ReturnsResult()
    {
        _context.Granted.Add(WidgetPermissions.SystemRead);
        var r = await Call("""{"id":2,"method":"system.get","params":{}}""");
        Assert.Null(ErrorCode(r));
        Assert.Equal(12.5, r.GetProperty("result").GetProperty("cpu").GetProperty("usage").GetDouble());
        Assert.Equal(1, _systemCalls);
    }

    [Fact]
    public async Task OtherPermissions_DoNotUnlockAMethod()
    {
        _context.Granted.UnionWith(new[] { WidgetPermissions.Storage, WidgetPermissions.Network, WidgetPermissions.ThemeRead });
        var r = await Call("""{"id":3,"method":"system.get"}""");
        Assert.Equal(BridgeErrors.PermissionDenied, ErrorCode(r));
    }

    [Fact]
    public async Task Parameters_AreForwarded()
    {
        var r = await Call("""{"id":4,"method":"echo","params":{"text":"bonjour"}}""");
        Assert.Equal("bonjour", r.GetProperty("result").GetString());
    }

    [Fact]
    public async Task UnknownMethod_IsReported()
    {
        Assert.Equal(BridgeErrors.MethodNotFound, ErrorCode(await Call("""{"id":5,"method":"fs.read"}""")));
    }

    [Fact]
    public async Task MissingMethod_IsInvalidRequest()
    {
        Assert.Equal(BridgeErrors.InvalidRequest, ErrorCode(await Call("""{"id":6}""")));
        Assert.Equal(BridgeErrors.InvalidRequest, ErrorCode(await Call("""{"id":7,"method":42}""")));
    }

    [Fact]
    public async Task HandlerErrors_AreMapped_WithoutLeakingInternalDetails()
    {
        Assert.Equal(BridgeErrors.QuotaExceeded, ErrorCode(await Call("""{"id":8,"method":"quota"}""")));

        var crash = await Call("""{"id":9,"method":"crash"}""");
        Assert.Equal(BridgeErrors.Internal, ErrorCode(crash));
        Assert.DoesNotContain("secret", crash.GetRawText());
    }

    [Theory]
    [InlineData("pas du json")]
    [InlineData("[1,2,3]")]
    [InlineData("\"texte\"")]
    [InlineData("""{"method":"echo"}""")]           // sans identifiant : pas de réponse
    [InlineData("""{"id":"1","method":"echo"}""")]  // identifiant non numérique
    public async Task NonRequests_GetNoResponse(string json)
    {
        Assert.Null(await _router.HandleAsync(_context, json));
    }

    [Fact]
    public async Task DeeplyNestedJson_IsRejected()
    {
        var json = """{"id":10,"method":"echo","params":""" + new string('[', 100) + new string(']', 100) + "}";
        Assert.Null(await _router.HandleAsync(_context, json));
    }

    [Fact]
    public void EventMessage_HasEventAndData()
    {
        var e = JsonDocument.Parse(BridgeRouter.EventMessage("theme", new { mode = "dark" })).RootElement;
        Assert.Equal("theme", e.GetProperty("event").GetString());
        Assert.Equal("dark", e.GetProperty("data").GetProperty("mode").GetString());
    }
}
