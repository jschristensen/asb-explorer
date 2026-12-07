using AsbExplorer.Services;

namespace AsbExplorer.Tests.Services;

public sealed class ConnectionStoreTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private string ProfilePath => Path.Combine(_dir.FullName, "connections.json");
    public void Dispose() => _dir.Delete(true);

    [Theory]
    [InlineData("{BROKEN")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"Name\":\"prod\"}]")]
    [InlineData("[{\"Name\":\"prod\",\"ConnectionString\":\"env:BAD=SECRET\"}]")]
    public async Task InvalidFileIsReportedAndPreservedUntilRepaired(string damaged)
    {
        await File.WriteAllTextAsync(ProfilePath, damaged);
        var store = new ConnectionStore(ProfilePath);
        var error = await Assert.ThrowsAsync<InvalidDataException>(store.LoadAsync);
        Assert.Contains(ProfilePath, error.Message);
        Assert.DoesNotContain("SECRET", error.ToString());
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.AddAsync(new("new", "env:VAR")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RemoveAsync("prod"));
        Assert.Equal(damaged, await File.ReadAllTextAsync(ProfilePath));
        await File.WriteAllTextAsync(ProfilePath, "[{\"Name\":\"legacy\",\"ConnectionString\":\"legacy-value\",\"NamespaceName\":null}]");
        await store.LoadAsync();
        Assert.Equal("legacy-value", store.GetByName("LEGACY")!.ConnectionString);
        await store.RemoveAsync("legacy");
        Assert.Empty(store.Connections);
    }

    [Fact]
    public async Task EditOfRemovedProfileDoesNotCreateReplacement()
    {
        var store = new ConnectionStore(ProfilePath);
        await store.LoadAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReplaceAsync("removed", new("new", "env:NEW")));
        Assert.Empty(store.Connections);
        Assert.False(File.Exists(ProfilePath));
    }

    [Fact]
    public async Task RenameToExistingNamePreservesBothProfiles()
    {
        var store = new ConnectionStore(ProfilePath);
        await store.LoadAsync();
        var original = new ServiceBusConnection("prod", "env:PROD");
        var other = new ServiceBusConnection("test", "env:TEST");
        await store.AddAsync(original);
        await store.AddAsync(other);
        var before = await File.ReadAllBytesAsync(ProfilePath);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReplaceAsync("prod", new("TEST", "env:NEW")));
        Assert.Equal([original, other], store.Connections);
        Assert.Equal(before, await File.ReadAllBytesAsync(ProfilePath));
    }

    [Fact]
    public async Task InvalidRenamePreservesOriginalProfileAndFile()
    {
        var store = new ConnectionStore(ProfilePath);
        await store.LoadAsync();
        var original = new ServiceBusConnection("prod", "env:PROD");
        await store.AddAsync(original);
        var before = await File.ReadAllBytesAsync(ProfilePath);

        await Assert.ThrowsAsync<ArgumentException>(() => store.ReplaceAsync("prod", new(" ", "env:NEW")));
        Assert.Equal(original, Assert.Single(store.Connections));
        Assert.Equal(before, await File.ReadAllBytesAsync(ProfilePath));
    }

    [Fact]
    public async Task RenameReplacesOriginalProfileInMemoryAndOnDisk()
    {
        var store = new ConnectionStore(ProfilePath);
        await store.LoadAsync();
        await store.AddAsync(new("old", "env:OLD"));
        var replacement = new ServiceBusConnection("new", "env:NEW");
        await store.ReplaceAsync("OLD", replacement);
        Assert.Equal(replacement, Assert.Single(store.Connections));
        await store.LoadAsync();
        Assert.Equal(replacement, Assert.Single(store.Connections));
    }

    [Fact]
    public async Task UnreadablePathIsNotTreatedAsMissing()
    {
        Directory.CreateDirectory(ProfilePath);
        var store = new ConnectionStore(ProfilePath);
        var error = await Assert.ThrowsAsync<IOException>(store.LoadAsync);
        Assert.Contains(ProfilePath, error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RemoveAsync("prod"));
    }

    [Fact]
    public async Task FailedReplacementDoesNotPublishUnsavedProfileOrLeaveTempFile()
    {
        var store = new ConnectionStore(ProfilePath);
        await store.LoadAsync();
        Directory.CreateDirectory(ProfilePath);
        await Assert.ThrowsAnyAsync<IOException>(() => store.AddAsync(new("prod", "env:VAR")));
        Assert.Empty(store.Connections);
        Assert.Empty(Directory.GetFiles(_dir.FullName));
    }

    [Fact]
    public async Task EditAndSaveKeepReferenceEvenAfterConnectionResolved()
    {
        var variable = $"ASB_TEST_{Guid.NewGuid():N}";
        var input = $"env:{variable}";
        var store = new ConnectionStore(ProfilePath);
        await store.LoadAsync(); // missing file is a new profile list
        await store.AddAsync(new("test", input));
        var reopened = new ConnectionStore(ProfilePath);
        await reopened.LoadAsync();
        var profile = Assert.Single(reopened.Connections);
        Assert.Equal(input, profile.ProfileInput);
        var error = Assert.Throws<InvalidOperationException>(() => profile.ConnectionString);
        Assert.Contains(variable, error.Message);
        try
        {
            Environment.SetEnvironmentVariable(variable, "fake-credential");
            Assert.Equal("fake-credential", profile.ConnectionString);
            await reopened.AddAsync(new("test", profile.ProfileInput)); // edit dialog round-trip
            var json = await File.ReadAllTextAsync(ProfilePath);
            Assert.Contains(input, json);
            Assert.DoesNotContain("fake-credential", json);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }
}
