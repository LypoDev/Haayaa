using System.Text.Json.Nodes;
using Haayaa.Core.Bridge;
using Haayaa.Core.Storage;

namespace Haayaa.Core.Tests;

public class WidgetStorageServiceTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly WidgetStorageService _storage;

    public WidgetStorageServiceTests() => _storage = new WidgetStorageService(_dir.Combine("storage"));

    public void Dispose()
    {
        _storage.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void SetGetRemove_RoundTrip()
    {
        _storage.Set("inst1", "config", new JsonObject { ["city"] = "Lyon", ["days"] = 5 });
        var value = _storage.Get("inst1", "config")!.AsObject();
        Assert.Equal("Lyon", (string?)value["city"]);
        Assert.Equal(5, (int?)value["days"]);
        Assert.Equal(new[] { "config" }, _storage.Keys("inst1"));

        Assert.True(_storage.Remove("inst1", "config"));
        Assert.Null(_storage.Get("inst1", "config"));
        Assert.False(_storage.Remove("inst1", "config"));
    }

    [Fact]
    public void ReturnedValues_AreCopies()
    {
        _storage.Set("inst1", "list", new JsonArray(1, 2));
        _storage.Get("inst1", "list")!.AsArray().Add(3);
        Assert.Equal(2, _storage.Get("inst1", "list")!.AsArray().Count);
    }

    [Fact]
    public void Instances_AreIsolated()
    {
        _storage.Set("inst1", "k", "a");
        _storage.Set("inst2", "k", "b");
        Assert.Equal("a", (string?)_storage.Get("inst1", "k"));
        Assert.Equal("b", (string?)_storage.Get("inst2", "k"));
        _storage.Clear("inst1");
        Assert.Empty(_storage.Keys("inst1"));
        Assert.Single(_storage.Keys("inst2"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void EmptyKey_IsInvalid(string? key)
    {
        var ex = Assert.Throws<BridgeException>(() => _storage.Set("inst1", key!, "x"));
        Assert.Equal(BridgeErrors.InvalidParams, ex.Code);
    }

    [Fact]
    public void KeyLength_IsLimited()
    {
        _storage.Set("inst1", new string('k', WidgetStorageService.MaxKeyLength), 1);
        var ex = Assert.Throws<BridgeException>(() => _storage.Set("inst1", new string('k', WidgetStorageService.MaxKeyLength + 1), 1));
        Assert.Equal(BridgeErrors.InvalidParams, ex.Code);
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("a/b")]
    [InlineData("C:")]
    [InlineData("")]
    public void UnsafeInstanceIds_AreRefused(string instanceId)
    {
        var ex = Assert.Throws<BridgeException>(() => _storage.Set(instanceId, "k", 1));
        Assert.Equal(BridgeErrors.InvalidRequest, ex.Code);
    }

    [Fact]
    public void Quota_IsEnforced_AndReplacingAValueReleasesItsSize()
    {
        var big = new string('x', 3 * 1024 * 1024);
        _storage.Set("inst1", "a", big);
        var ex = Assert.Throws<BridgeException>(() => _storage.Set("inst1", "b", big));
        Assert.Equal(BridgeErrors.QuotaExceeded, ex.Code);
        Assert.Null(_storage.Get("inst1", "b"));

        _storage.Set("inst1", "a", big + "y"); // remplace : ne compte qu'une fois
        Assert.InRange(_storage.GetUsage("inst1"), big.Length, WidgetStorageService.QuotaBytes);

        _storage.Remove("inst1", "a");
        _storage.Set("inst1", "b", big); // l'espace a été libéré
    }

    [Fact]
    public void Values_ArePersisted_AndDeleteRemovesTheFile()
    {
        _storage.Set("inst1", "note", "Bonjour « ça va ? » 👋");
        _storage.Flush();
        Assert.Contains("inst1", _storage.ListStoredInstances());

        using (var reloaded = new WidgetStorageService(_dir.Combine("storage")))
        {
            Assert.Equal("Bonjour « ça va ? » 👋", (string?)reloaded.Get("inst1", "note"));
        }

        _storage.Delete("inst1");
        Assert.DoesNotContain("inst1", _storage.ListStoredInstances());
        Assert.Null(_storage.Get("inst1", "note"));
    }

    [Fact]
    public void CorruptedFile_StartsEmpty()
    {
        Directory.CreateDirectory(_dir.Combine("storage"));
        File.WriteAllText(_dir.Combine("storage", "inst9.json"), "{ pas du json");
        Assert.Empty(_storage.Keys("inst9"));
        _storage.Set("inst9", "k", 1);
        Assert.Equal(1, (int?)_storage.Get("inst9", "k"));
    }
}
