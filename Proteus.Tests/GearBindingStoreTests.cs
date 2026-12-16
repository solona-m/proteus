using System;
using System.Collections.Generic;
using System.IO;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

public class GearBindingStoreTests
{
    private static GearBinding Shorts(string itemName = "Shorts") => new()
    {
        Slot = "Legs", ItemId = 12345, ItemName = itemName, ModelSet = 6255,
        CapturedUtc = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc),
        Mods =
        {
            new ProteusModBinding
            {
                ModDirectory = "Strümpfe – Spitze", Enabled = true, Priority = 5,
                Options = new() { ["Größe"] = new List<string> { "Groß" } },
            },
        },
    };

    [Fact]
    [Trait("Plan", "AC-gear-bindings-9")]
    [Trait("Plan", "EDGE-gear-bindings-27")]
    public void Round_trip_keeps_non_ascii_unescaped()
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "gear_bindings.json");
        var store = new GearBindingStore();
        store.Set(Shorts("ショートパンツ"));

        new GearBindingFile(path, null).SaveNow(store);
        var text = File.ReadAllText(path);
        Assert.Contains("ショートパンツ", text);
        Assert.Contains("Strümpfe – Spitze", text);
        Assert.DoesNotContain("\\u", text);

        var loaded = GearBindingStore.Load(path, null);
        var b = Assert.Single(loaded.All);
        Assert.Equal(new GearKey("Legs", 12345), b.Key);
        Assert.Equal("ショートパンツ", b.ItemName);
        Assert.Equal(6255, b.ModelSet);
        var m = Assert.Single(b.Mods);
        Assert.Equal("Strümpfe – Spitze", m.ModDirectory);
        Assert.Equal(new[] { "Groß" }, m.Options["Größe"]);
        Assert.False(b.Session);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-26")]
    public void Future_version_and_corrupt_file_load_empty()
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "gear_bindings.json");

        File.WriteAllText(path, "{ \"Version\": 2, \"Bindings\": [ { \"Slot\": \"Legs\", \"ItemId\": 1 } ] }");
        Assert.Empty(GearBindingStore.Load(path, null).All);

        File.WriteAllText(path, "{ not json");
        Assert.Empty(GearBindingStore.Load(path, null).All);

        Assert.Empty(GearBindingStore.Load(Path.Combine(dir.Path, "missing.json"), null).All);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Session_bindings_are_never_serialised()
    {
        var store = new GearBindingStore();
        store.Set(Shorts());
        var session = new GearBinding { Slot = "Feet", ItemId = 777, ItemName = "Session boots" };
        Assert.Equal(SessionAdd.Added, store.TryAddSession(session));

        var json = store.Serialize();
        Assert.DoesNotContain("Session boots", json);
        Assert.Contains("Shorts", json);
        Assert.Equal(2, store.All.Count);

        Assert.Equal(1, store.RemoveSessionBindings());
        Assert.Single(store.All);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-36")]
    public void TryAddSession_refuses_key_with_stored_binding()
    {
        var store = new GearBindingStore();
        var saved = Shorts();
        store.Set(saved);

        var session = new GearBinding { Slot = "Legs", ItemId = 12345, ItemName = "harness" };
        Assert.Equal(SessionAdd.StoredExists, store.TryAddSession(session));
        Assert.Same(saved, store.Find(new GearKey("Legs", 12345)));

        var other = new GearBinding { Slot = "Feet", ItemId = 9 };
        Assert.Equal(SessionAdd.Added, store.TryAddSession(other));
        Assert.Equal(SessionAdd.Replaced, store.TryAddSession(new GearBinding { Slot = "Feet", ItemId = 9 }));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-9")]
    public void MoveMod_rewrites_records_and_drops_stale_new_name()
    {
        var store = new GearBindingStore();
        var b = Shorts();
        b.Mods.Add(new ProteusModBinding { ModDirectory = "New name" });
        store.Set(b);

        Assert.Equal(1, store.MoveMod("strümpfe – spitze", "New name"));
        var m = Assert.Single(store.Find(b.Key)!.Mods);
        Assert.Equal("New name", m.ModDirectory);
        Assert.Equal(5, m.Priority);
    }
}
