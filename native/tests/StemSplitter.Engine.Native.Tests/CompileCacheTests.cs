namespace StemSplitter.Engine.Native.Tests;

public class CompileCacheTests : IDisposable
{
    private readonly TempPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private string ModelDir => Path.Combine(_paths.ModelsRoot, "htdemucs");

    private static void FakeCompile(string package, string compiled)
    {
        Assert.True(Directory.Exists(package));
        Directory.CreateDirectory(compiled);
        File.WriteAllText(Path.Combine(compiled, "model.mil"), "compiled");
    }

    [Fact]
    public void The_key_is_the_start_of_the_tree_hash_and_the_compile_lives_under_cache()
    {
        Manifests.FakeInstall(_paths, tree: "0A17FB9C0007E7E3" + new string('1', 48));
        var cache = new CoreMLCompileCache(ModelDir, "htdemucs.net.mlpackage");

        Assert.Equal("0a17fb9c0007e7e3", cache.Key);
        Assert.Equal(Path.Combine(ModelDir, "cache", "0a17fb9c0007e7e3", "htdemucs.net.mlmodelc"), cache.CompiledPath);
        Assert.False(cache.IsCompiled);
    }

    [Fact]
    public void A_package_without_a_tree_hash_gets_a_key_that_changes_with_its_files()
    {
        Manifests.FakeInstall(_paths);
        File.Delete(Path.Combine(ModelDir, "htdemucs.net.mlpackage.tree.sha256"));
        string first = new CoreMLCompileCache(ModelDir, "htdemucs.net.mlpackage").Key;
        Assert.Equal(first, new CoreMLCompileCache(ModelDir, "htdemucs.net.mlpackage").Key);

        File.WriteAllText(Path.Combine(ModelDir, "htdemucs.net.mlpackage", "Data", "weights.bin"), "changed weights");
        string second = new CoreMLCompileCache(ModelDir, "htdemucs.net.mlpackage").Key;

        Assert.NotEqual(first, second);
        Assert.Equal(16, second.Length);
    }

    [Fact]
    public void Compiling_happens_once_and_lands_by_rename()
    {
        Manifests.FakeInstall(_paths);
        var cache = new CoreMLCompileCache(ModelDir, "htdemucs.net.mlpackage");
        int compiles = 0;

        Assert.True(cache.EnsureCompiled((p, c) => { compiles++; FakeCompile(p, c); }));
        Assert.False(cache.EnsureCompiled((p, c) => { compiles++; FakeCompile(p, c); }));

        Assert.Equal(1, compiles);
        Assert.True(File.Exists(Path.Combine(cache.CompiledPath, "model.mil")));
        Assert.Equal(new[] { cache.Key }, Directory.GetDirectories(cache.Root).Select(Path.GetFileName));
    }

    [Fact]
    public void A_failed_compile_leaves_nothing_behind()
    {
        Manifests.FakeInstall(_paths);
        var cache = new CoreMLCompileCache(ModelDir, "htdemucs.net.mlpackage");

        var ex = Assert.Throws<CoreMLException>(() => cache.EnsureCompiled((p, c) =>
        {
            Directory.CreateDirectory(c);
            File.WriteAllText(Path.Combine(c, "half"), "x");
            throw new CoreMLException("Core ML could not compile the model: test.");
        }));

        Assert.Contains("test", ex.Message);
        Assert.False(cache.IsCompiled);
        Assert.Empty(Directory.GetDirectories(cache.Root));
    }

    [Fact]
    public void Stale_compiles_and_old_temp_folders_go_but_the_current_key_and_a_fresh_temp_stay()
    {
        Manifests.FakeInstall(_paths);
        var cache = new CoreMLCompileCache(ModelDir, "htdemucs.net.mlpackage");
        cache.EnsureCompiled(FakeCompile);
        string old = Directory.CreateDirectory(Path.Combine(cache.Root, "ffffffffffffffff")).FullName;
        string oldTemp = Directory.CreateDirectory(Path.Combine(cache.Root, cache.Key + ".tmp-old")).FullName;
        Directory.SetLastWriteTimeUtc(oldTemp, DateTime.UtcNow.AddHours(-2));
        string freshTemp = Directory.CreateDirectory(Path.Combine(cache.Root, cache.Key + ".tmp-fresh")).FullName;

        cache.RemoveStale();

        Assert.True(cache.IsCompiled);
        Assert.False(Directory.Exists(old));
        Assert.False(Directory.Exists(oldTemp));
        Assert.True(Directory.Exists(freshTemp));
    }

    [Fact]
    public void Invalidate_removes_this_key_only()
    {
        Manifests.FakeInstall(_paths);
        var cache = new CoreMLCompileCache(ModelDir, "htdemucs.net.mlpackage");
        cache.EnsureCompiled(FakeCompile);
        string other = Directory.CreateDirectory(Path.Combine(cache.Root, "ffffffffffffffff")).FullName;

        cache.Invalidate();

        Assert.False(cache.IsCompiled);
        Assert.True(Directory.Exists(other));
    }
}
