namespace Fleetcfg.Tests;

public class AtomicFileTests
{
    [Fact]
    public void Creates_missing_file_and_parent_folders()
    {
        using var box = new Sandbox();
        string path = box.HomePath("a/b/c.txt");

        AtomicFile.Write(path, "hello"u8.ToArray());

        Assert.Equal("hello", File.ReadAllText(path));
    }

    [Fact]
    public void Replaces_existing_file_and_leaves_no_temp_files()
    {
        using var box = new Sandbox();
        string path = box.HomeFile("x.json", "old");

        AtomicFile.Write(path, "new"u8.ToArray());

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Failed_rename_leaves_target_untouched_and_cleans_temp()
    {
        using var box = new Sandbox();
        // A folder where the file should go makes the final rename fail on every OS.
        string path = box.HomePath("blocked");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "keep.txt"), "keep");

        // Windows reports UnauthorizedAccessException, Linux IOException; the engine treats both as "failed".
        Exception e = Assert.ThrowsAny<Exception>(() => AtomicFile.Write(path, "new"u8.ToArray()));
        Assert.True(e is IOException or UnauthorizedAccessException, e.GetType().Name);

        Assert.True(Directory.Exists(path));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "keep.txt")));
        Assert.Empty(Directory.GetFiles(box.Home, "*.tmp"));
    }
}
