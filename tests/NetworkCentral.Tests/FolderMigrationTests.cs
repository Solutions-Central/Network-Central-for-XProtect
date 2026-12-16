using NetworkCentral.Core.Storage;

namespace NetworkCentral.Tests;

public class FolderMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nc-migrate-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void Copies_the_old_files_once_and_never_overwrites_or_removes()
    {
        string old = Path.Combine(_root, "XpUnifi");
        string now = Path.Combine(_root, "NetworkCentral");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "server-key.bin"), "key");
        File.WriteAllText(Path.Combine(old, "switch-order.json"), "old order");
        Directory.CreateDirectory(now);
        File.WriteAllText(Path.Combine(now, "switch-order.json"), "new order");

        Assert.Equal(1, FolderMigration.CopyOnce(old, now));
        Assert.Equal("key", File.ReadAllText(Path.Combine(now, "server-key.bin")));
        Assert.Equal("new order", File.ReadAllText(Path.Combine(now, "switch-order.json")));
        Assert.True(File.Exists(Path.Combine(old, "server-key.bin")));

        // Once only: a file the administrator deletes afterwards is not brought back.
        File.Delete(Path.Combine(now, "server-key.bin"));
        Assert.Equal(0, FolderMigration.CopyOnce(old, now));
        Assert.False(File.Exists(Path.Combine(now, "server-key.bin")));
    }

    [Fact]
    public void Nothing_happens_without_an_old_folder()
    {
        string now = Path.Combine(_root, "NetworkCentral");
        Assert.Equal(0, FolderMigration.CopyOnce(Path.Combine(_root, "XpUnifi"), now));
        Assert.False(Directory.Exists(now));
    }
}
