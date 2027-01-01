// =====================================================================
// Build cache integration tests — coverage matrix
// =====================================================================
//
// Validates the full pipeline (Patcher → ILC → ASM → CC → Linker → ISO):
//   - All steps are skipped when nothing changed.
//   - Each source-language change rebuilds only its own step + downstream
//     (managed → managed, ASM → ASM, C → C) and leaves the unrelated
//     compilation steps strictly cached.
//   - Content-hash filenames for ASM/CC create new outputs on edit and
//     cleanly orphan-remove the previous ones.
//   - Adding/removing a source file is reflected in the object directory.
//
// Coverage matrix (OK = explicit assertion, - = not exercised by this test).
// Cell labels:
//   "snapshot eq"     = filename set + per-file mtimes byte-for-byte unchanged
//   "rebuilds (keys)" = content-hash filename set differs (new obj, old orphaned)
//   "add/del cleanup" = add temp source -> obj created; delete -> obj cleaned
//   "edit/revert RT"  = edit source -> new content-hash name + old orphaned;
//                       revert source -> original content-hash name returns
//
// |-----------------------------------------------------------------------------------------------------------------------------------------------------|
// | Test            | Patcher             | ILC                 | ASM                | CC                 | Linker              | ISO                 |
// |-----------------|---------------------|---------------------|---------------------|---------------------|---------------------|---------------------|
// | T01 Clean       | runs                | runs                | runs                | runs                | runs                | runs                |
// | T02 No-change   | OK hit + hash mtime | OK hit + hash mtime | OK snapshot eq      | OK snapshot eq      | OK hit + hash mtime | OK hit + hash mtime |
// | T03 C# change   | kernel only         | rebuilds            | OK snapshot eq      | OK snapshot eq      | rebuilds (mtime)    | rebuilds (mtime)    |
// | T04 C# revert   | OK hit              | OK hit              | OK hit              | OK hit              | OK hit              | OK hit              |
// | T05 ASM change  | OK hit              | OK hit + mtime eq   | rebuilds (keys)     | OK snapshot eq      | rebuilds (mtime)    | rebuilds (mtime)    |
// | T06 ASM revert  | OK hit              | OK hit              | OK hit              | OK hit              | OK hit              | OK hit              |
// | T07 C change    | OK hit              | OK hit + mtime eq   | OK snapshot eq      | rebuilds (keys)     | rebuilds (mtime)    | rebuilds (mtime)    |
// | T08 C revert    | OK hit              | OK hit              | OK hit              | OK hit              | OK hit              | OK hit              |
// | T09 CC orphan  | -                   | -                   | -                   | add/del cleanup     | -                   | -                   |
// | T10 ASM orphan | -                   | -                   | add/del cleanup     | -                   | -                   | -                   |
// | T11 ASM hash   | -                   | -                   | edit/revert RT      | -                   | -                   | -                   |
// | T12 CC hash    | -                   | -                   | -                   | edit/revert RT      | -                   | -                   |
// | T13 Clean+cache | runs -> OK hit      | runs -> OK hit      | runs -> snapshot eq | runs -> snapshot eq | runs -> OK hit      | runs -> OK hit      |
// | T14 Switch flip | OK hit              | rebuilds (mtime)    | OK snapshot eq      | OK snapshot eq      | rebuilds (mtime)    | rebuilds (mtime)    |
// | T15 isoFiles    | OK hit              | OK hit              | -                   | -                   | OK hit              | rebuilds (mtime)    |
// | T16 /boot clash | build fails         | -                   | -                   | -                   | -                   | -                   |
// | T17 Kernel plug | kernel + its target | rebuilds            | -                   | -                   | -                   | -                   |
// | T18 Coverage    | every assembly      | rebuilds            | -                   | -                   | -                   | -                   |
// | T19 Patch fails | build fails         | -                   | -                   | -                   | -                   | -                   |
// | T20 C flags     | OK hit              | OK hit + mtime eq   | OK snapshot eq      | rebuilds (keys)     | rebuilds (mtime)    | rebuilds (mtime)    |
// |-----------------------------------------------------------------------------------------------------------------------------------------------------|
//
// =====================================================================

using System.Text.RegularExpressions;

namespace Cosmos.Tests.BuildCache;
[Collection("BuildCache")]
[TestCaseOrderer("Cosmos.Tests.BuildCache.PriorityOrderer", "Cosmos.Tests.BuildCache")]
public class BuildCacheTests : IClassFixture<BuildFixture>
{
    private readonly BuildFixture _fixture;

    public BuildCacheTests(BuildFixture fixture)
    {
        _fixture = fixture;
    }

    // ==================================================================
    // Helpers
    // ==================================================================

    /// <summary>Snapshot filename → mtime for every file matching the pattern.</summary>
    private static Dictionary<string, DateTime> SnapshotDir(string dir, string pattern)
    {
        if (!Directory.Exists(dir))
        {
            return new Dictionary<string, DateTime>();
        }
        return Directory.GetFiles(dir, pattern)
            .ToDictionary(f => Path.GetFileName(f), f => File.GetLastWriteTimeUtc(f));
    }

    /// <summary>Assert two directory snapshots are byte-for-byte identical (same files, same mtimes).</summary>
    private static void AssertSnapshotEqual(
        Dictionary<string, DateTime> before,
        Dictionary<string, DateTime> after,
        string label)
    {
        string beforeKeys = string.Join(",", before.Keys.OrderBy(k => k));
        string afterKeys = string.Join(",", after.Keys.OrderBy(k => k));
        Assert.True(beforeKeys == afterKeys,
            $"{label}: file set changed.\n  before: [{beforeKeys}]\n  after:  [{afterKeys}]");

        foreach (string key in before.Keys)
        {
            Assert.True(before[key] == after[key],
                $"{label}: file '{key}' was rewritten ({before[key]:O} → {after[key]:O})");
        }
    }

    private static void AssertAllCacheHits(BuildResult result, string label)
    {
        Assert.True(result.Stdout.Contains("Patcher cache hit"), $"{label}: missing patcher cache hit\n{result.Output}");
        Assert.True(result.Stdout.Contains("ILC cache hit"), $"{label}: missing ILC cache hit\n{result.Output}");
        Assert.True(result.Stdout.Contains("Linker cache hit"), $"{label}: missing linker cache hit\n{result.Output}");
        Assert.True(result.Stdout.Contains("ISO cache hit"), $"{label}: missing ISO cache hit\n{result.Output}");
    }

    /// <summary>The file names of the assemblies a build ran the patcher on, sorted.</summary>
    private static List<string> PatchedAssemblies(BuildResult result)
    {
        return [.. Regex.Matches(result.Stdout, @"Batch patching: (.+?) -> ")
            .Select(m => Path.GetFileName(m.Groups[1].Value.Trim()))
            .Distinct()
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>Asserts that a build patched every assembly it patches, keeping no earlier output.</summary>
    private static void AssertEveryAssemblyPatched(BuildResult result, string label)
    {
        Assert.True(result.Success, $"{label}: build failed:\n{result.Output}");
        Match counts = Regex.Match(result.Stdout, @"Patching (\d+) of (\d+) assemblies");
        Assert.True(counts.Success, $"{label}: the patcher did not run\n{result.Output}");
        Assert.Equal(counts.Groups[2].Value, counts.Groups[1].Value);
        Assert.DoesNotContain("Patcher cache hit", result.Stdout);
    }

    /// <summary>Asserts that a build failed on the patcher's run for the kernel, naming it.</summary>
    private static void AssertKernelPatchFailed(BuildResult result, string label)
    {
        Assert.False(result.Success, $"{label}: the build should fail:\n{result.Output}");
        Assert.Matches(@"Cosmos\.Patcher failed for ""[^""]*DevKernel\.dll""", result.Output);
    }

    /// <summary>Builds and asserts that the ISO, and nothing upstream of it, was rebuilt.</summary>
    private void AssertIsoOnlyRebuild(string label)
    {
        DateTime elfBefore = File.GetLastWriteTimeUtc(_fixture.ElfFile);
        DateTime isoBefore = File.GetLastWriteTimeUtc(_fixture.IsoFile);

        Thread.Sleep(1100);
        BuildResult result = _fixture.Build();

        Assert.True(result.Success, $"{label}: build failed:\n{result.Output}");
        Assert.True(result.Stdout.Contains("Patcher cache hit"), $"{label}: missing patcher cache hit\n{result.Output}");
        Assert.True(result.Stdout.Contains("ILC cache hit"), $"{label}: missing ILC cache hit\n{result.Output}");
        Assert.True(result.Stdout.Contains("Linker cache hit"), $"{label}: missing linker cache hit\n{result.Output}");
        Assert.True(result.Stdout.Contains("ISO created at:"), $"{label}: the ISO was not rebuilt\n{result.Output}");
        Assert.Equal(elfBefore, File.GetLastWriteTimeUtc(_fixture.ElfFile));
        Assert.NotEqual(isoBefore, File.GetLastWriteTimeUtc(_fixture.IsoFile));
    }

    // ==================================================================
    // TEST 1: Clean build — full pipeline, no cache hits
    // ==================================================================
    [Fact, TestPriority(1)]
    public void T01_CleanBuild_ProducesAllOutputs()
    {
        if (Directory.Exists(_fixture.ObjDir))
        {
            Directory.Delete(_fixture.ObjDir, true);
        }

        BuildResult result = _fixture.Build();

        Assert.True(result.Success, $"Clean build failed:\n{result.Output}");
        Assert.True(File.Exists(_fixture.ElfFile), "ELF binary not produced");
        Assert.True(File.Exists(_fixture.IsoFile), "ISO not produced");
        Assert.True(File.Exists(_fixture.PatcherHashFile), "Patcher cache hash not written");
        Assert.True(File.Exists(_fixture.IlcHashFile), "ILC cache hash not written");
        Assert.True(File.Exists(_fixture.LinkHashFile), "Link cache hash not written");
        Assert.True(File.Exists(_fixture.IsoHashFile), "ISO cache hash not written");
        Assert.True(File.Exists(_fixture.IlcOutput), "ILC .o not produced");
        Assert.True(Directory.Exists(_fixture.AsmObjDir) && Directory.GetFiles(_fixture.AsmObjDir, "*.obj").Length > 0,
            "ASM produced no .obj files");
        Assert.True(Directory.Exists(_fixture.CObjDir) && Directory.GetFiles(_fixture.CObjDir, "*.o").Length > 0,
            "CC produced no .o files");

        Assert.DoesNotContain("cache hit", result.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    // ==================================================================
    // TEST 2: No-change rebuild — every step cached, nothing rewritten
    //
    // Strict invariants:
    //   - All four cache-hit messages present.
    //   - No "actually compiled" log lines.
    //   - ELF / ISO / ILC output mtimes unchanged.
    //   - All four hash files unchanged (no cache layer rewrote its file).
    //   - ASM .obj snapshot byte-for-byte identical.
    //   - CC  .o   snapshot byte-for-byte identical.
    // ==================================================================
    [Fact, TestPriority(2)]
    public void T02_NoChangeRebuild_AllStepsCached()
    {
        DateTime elfBefore = File.GetLastWriteTimeUtc(_fixture.ElfFile);
        DateTime isoBefore = File.GetLastWriteTimeUtc(_fixture.IsoFile);
        DateTime ilcBefore = File.GetLastWriteTimeUtc(_fixture.IlcOutput);
        DateTime patcherHashBefore = File.GetLastWriteTimeUtc(_fixture.PatcherHashFile);
        DateTime ilcHashBefore = File.GetLastWriteTimeUtc(_fixture.IlcHashFile);
        DateTime linkHashBefore = File.GetLastWriteTimeUtc(_fixture.LinkHashFile);
        DateTime isoHashBefore = File.GetLastWriteTimeUtc(_fixture.IsoHashFile);
        Dictionary<string, DateTime> asmObjBefore = SnapshotDir(_fixture.AsmObjDir, "*.obj");
        Dictionary<string, DateTime> cObjBefore = SnapshotDir(_fixture.CObjDir, "*.o");

        Thread.Sleep(1100);
        BuildResult result = _fixture.Build();

        Assert.True(result.Success, $"No-change rebuild failed:\n{result.Output}");

        AssertAllCacheHits(result, "no-change rebuild");

        // No step should have actually compiled anything
        Assert.DoesNotContain("Batch patching:", result.Stdout);
        Assert.DoesNotContain("[ILC] Compiling:", result.Stdout);
        Assert.DoesNotContain("Built ELF:", result.Stdout);
        Assert.DoesNotContain("ISO created at:", result.Stdout);

        // Output artifact timestamps unchanged
        Assert.Equal(elfBefore, File.GetLastWriteTimeUtc(_fixture.ElfFile));
        Assert.Equal(isoBefore, File.GetLastWriteTimeUtc(_fixture.IsoFile));
        Assert.Equal(ilcBefore, File.GetLastWriteTimeUtc(_fixture.IlcOutput));

        // No cache layer rewrote its hash file
        Assert.Equal(patcherHashBefore, File.GetLastWriteTimeUtc(_fixture.PatcherHashFile));
        Assert.Equal(ilcHashBefore, File.GetLastWriteTimeUtc(_fixture.IlcHashFile));
        Assert.Equal(linkHashBefore, File.GetLastWriteTimeUtc(_fixture.LinkHashFile));
        Assert.Equal(isoHashBefore, File.GetLastWriteTimeUtc(_fixture.IsoHashFile));

        // ASM and CC object directories untouched
        AssertSnapshotEqual(asmObjBefore, SnapshotDir(_fixture.AsmObjDir, "*.obj"), "ASM .obj");
        AssertSnapshotEqual(cObjBefore, SnapshotDir(_fixture.CObjDir, "*.o"), "CC .o");
    }

    // ==================================================================
    // TEST 3: C# change → only patcher + ILC + linker + ISO rebuild.
    //                     ASM and CC stay strictly cached, and the
    //                     patcher runs on the kernel alone: it plugs no
    //                     type of another assembly, so System.Private.CoreLib
    //                     and the other patched references are kept.
    // ==================================================================
    [Fact, TestPriority(3)]
    public void T03_CSharpChange_RebuildsManagedOnly()
    {
        DateTime elfBefore = File.GetLastWriteTimeUtc(_fixture.ElfFile);
        DateTime isoBefore = File.GetLastWriteTimeUtc(_fixture.IsoFile);
        DateTime ilcBefore = File.GetLastWriteTimeUtc(_fixture.IlcOutput);
        DateTime coreLibBefore = File.GetLastWriteTimeUtc(_fixture.PatchedCoreLib);
        Dictionary<string, DateTime> asmObjBefore = SnapshotDir(_fixture.AsmObjDir, "*.obj");
        Dictionary<string, DateTime> cObjBefore = SnapshotDir(_fixture.CObjDir, "*.o");

        Thread.Sleep(1100);
        using IDisposable marker = _fixture.InjectMarker(_fixture.DevKernelCs, "cs");
        BuildResult result = _fixture.Build();

        Assert.True(result.Success, $"Build after C# change failed:\n{result.Output}");

        // Patcher + ILC must actually run.
        // (`dotnet publish` runs the pipeline twice; the second pass legitimately
        //  hits cache, so we cannot assert "cache hit absent" — we assert the
        //  rebuild messages and timestamps changed instead.)
        Assert.Contains("Batch patching:", result.Stdout);
        Assert.Contains("[ILC] Compiling:", result.Stdout);

        // The kernel is the one assembly patched again.
        Assert.Equal(["DevKernel.dll"], PatchedAssemblies(result));
        Assert.Equal(coreLibBefore, File.GetLastWriteTimeUtc(_fixture.PatchedCoreLib));

        // ASM and CC object directories must be untouched (managed change
        // doesn't affect ASM or C compilation inputs).
        AssertSnapshotEqual(asmObjBefore, SnapshotDir(_fixture.AsmObjDir, "*.obj"),
            "ASM .obj after C# change");
        AssertSnapshotEqual(cObjBefore, SnapshotDir(_fixture.CObjDir, "*.o"),
            "CC .o after C# change");

        // Downstream artifacts must be rewritten.
        Assert.NotEqual(ilcBefore, File.GetLastWriteTimeUtc(_fixture.IlcOutput));
        Assert.NotEqual(elfBefore, File.GetLastWriteTimeUtc(_fixture.ElfFile));
        Assert.NotEqual(isoBefore, File.GetLastWriteTimeUtc(_fixture.IsoFile));
    }

    // ==================================================================
    // TEST 4: C# revert restores full cache.
    // ==================================================================
    [Fact, TestPriority(4)]
    public void T04_CSharpRevert_RestoresCache()
    {
        // Marker was reverted by the using-disposable in T03. Two builds:
        // first stabilizes (C# compiler may produce non-deterministic bytes),
        // second verifies all four caches hit.
        BuildResult stabilize = _fixture.Build();
        Assert.True(stabilize.Success, $"Stabilize build failed:\n{stabilize.Output}");

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after C# revert");
    }

    // ==================================================================
    // TEST 5: ASM change → only ASM + linker + ISO rebuild.
    //                      Patcher, ILC and CC stay strictly cached.
    // ==================================================================
    [Fact, TestPriority(5)]
    public void T05_AsmChange_RebuildsAsmOnly()
    {
        DateTime ilcBefore = File.GetLastWriteTimeUtc(_fixture.IlcOutput);
        DateTime elfBefore = File.GetLastWriteTimeUtc(_fixture.ElfFile);
        DateTime isoBefore = File.GetLastWriteTimeUtc(_fixture.IsoFile);
        Dictionary<string, DateTime> asmObjBefore = SnapshotDir(_fixture.AsmObjDir, "*.obj");
        Dictionary<string, DateTime> cObjBefore = SnapshotDir(_fixture.CObjDir, "*.o");

        Thread.Sleep(1100);
        using IDisposable marker = _fixture.InjectMarker(_fixture.AsmFile, "asm");
        BuildResult result = _fixture.Build();

        Assert.True(result.Success, $"Build after ASM change failed:\n{result.Output}");

        // Patcher + ILC stay cached and the ILC output is byte-identical.
        Assert.Contains("Patcher cache hit", result.Stdout);
        Assert.Contains("ILC cache hit", result.Stdout);
        Assert.Equal(ilcBefore, File.GetLastWriteTimeUtc(_fixture.IlcOutput));

        // CC C objects must be byte-for-byte unchanged.
        AssertSnapshotEqual(cObjBefore, SnapshotDir(_fixture.CObjDir, "*.o"),
            "CC .o after ASM change");

        // ASM .obj set must change (content-hash filename → new file, old orphan removed).
        Dictionary<string, DateTime> asmObjAfter = SnapshotDir(_fixture.AsmObjDir, "*.obj");
        string asmKeysBefore = string.Join(",", asmObjBefore.Keys.OrderBy(k => k));
        string asmKeysAfter = string.Join(",", asmObjAfter.Keys.OrderBy(k => k));
        Assert.NotEqual(asmKeysBefore, asmKeysAfter);

        // Linker + ISO must rebuild.
        Assert.NotEqual(elfBefore, File.GetLastWriteTimeUtc(_fixture.ElfFile));
        Assert.NotEqual(isoBefore, File.GetLastWriteTimeUtc(_fixture.IsoFile));
    }

    // ==================================================================
    // TEST 6: ASM revert restores full cache.
    // ==================================================================
    [Fact, TestPriority(6)]
    public void T06_AsmRevert_RestoresCache()
    {
        // Marker was reverted by the using-disposable in T05. The first build
        // re-hashes the asm to its original content; ASM regenerates the
        // original-content .obj filename and orphans the modified one. Second
        // build then hits all four caches.
        BuildResult stabilize = _fixture.Build();
        Assert.True(stabilize.Success, $"Stabilize build failed:\n{stabilize.Output}");

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after ASM revert");
    }

    // ==================================================================
    // TEST 7: C change → only CC + linker + ISO rebuild.
    //                    Patcher, ILC and ASM stay strictly cached.
    // ==================================================================
    [Fact, TestPriority(7)]
    public void T07_CChange_RebuildsCCOnly()
    {
        DateTime ilcBefore = File.GetLastWriteTimeUtc(_fixture.IlcOutput);
        DateTime elfBefore = File.GetLastWriteTimeUtc(_fixture.ElfFile);
        DateTime isoBefore = File.GetLastWriteTimeUtc(_fixture.IsoFile);
        Dictionary<string, DateTime> asmObjBefore = SnapshotDir(_fixture.AsmObjDir, "*.obj");
        Dictionary<string, DateTime> cObjBefore = SnapshotDir(_fixture.CObjDir, "*.o");

        Thread.Sleep(1100);
        using IDisposable marker = _fixture.InjectMarker(_fixture.CFile, "c");
        BuildResult result = _fixture.Build();

        Assert.True(result.Success, $"Build after C change failed:\n{result.Output}");

        // Patcher + ILC stay cached and ILC output is byte-identical.
        Assert.Contains("Patcher cache hit", result.Stdout);
        Assert.Contains("ILC cache hit", result.Stdout);
        Assert.Equal(ilcBefore, File.GetLastWriteTimeUtc(_fixture.IlcOutput));

        // ASM ASM objects must be byte-for-byte unchanged.
        AssertSnapshotEqual(asmObjBefore, SnapshotDir(_fixture.AsmObjDir, "*.obj"),
            "ASM .obj after C change");

        // CC .o set must change (content-hash filename → new file, old orphan removed).
        Dictionary<string, DateTime> cObjAfter = SnapshotDir(_fixture.CObjDir, "*.o");
        string cKeysBefore = string.Join(",", cObjBefore.Keys.OrderBy(k => k));
        string cKeysAfter = string.Join(",", cObjAfter.Keys.OrderBy(k => k));
        Assert.NotEqual(cKeysBefore, cKeysAfter);

        // Linker + ISO must rebuild.
        Assert.NotEqual(elfBefore, File.GetLastWriteTimeUtc(_fixture.ElfFile));
        Assert.NotEqual(isoBefore, File.GetLastWriteTimeUtc(_fixture.IsoFile));
    }

    // ==================================================================
    // TEST 8: C revert restores full cache.
    // ==================================================================
    [Fact, TestPriority(8)]
    public void T08_CRevert_RestoresCache()
    {
        BuildResult stabilize = _fixture.Build();
        Assert.True(stabilize.Success, $"Stabilize build failed:\n{stabilize.Output}");

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after C revert");
    }

    // ==================================================================
    // TEST 9: CC orphan cleanup — deleted C file's object is removed.
    // ==================================================================
    [Fact, TestPriority(9)]
    public void T09_CCOrphanCleanup_RemovesStaleObject()
    {
        string tempC = Path.Combine(_fixture.DevKernelCDir, "cache_test_orphan.c");

        File.WriteAllText(tempC, "// temp\nvoid cache_test_orphan_fn(void) {}\n");
        try
        {
            BuildResult result = _fixture.Build();
            Assert.True(result.Success, $"Build with temp C file failed:\n{result.Output}");

            string[] orphanObjs = Directory.GetFiles(_fixture.CObjDir, "cache_test_orphan-*");
            Assert.NotEmpty(orphanObjs);
        }
        finally
        {
            if (File.Exists(tempC))
            {
                File.Delete(tempC);
            }
        }

        BuildResult result2 = _fixture.Build();
        Assert.True(result2.Success, $"Rebuild after C deletion failed:\n{result2.Output}");

        string[] remaining = Directory.GetFiles(_fixture.CObjDir, "cache_test_orphan-*");
        Assert.Empty(remaining);
    }

    // ==================================================================
    // TEST 10: ASM orphan cleanup — deleted ASM file's object is removed.
    //
    // Drops a self-contained .s file alongside Runtime.s in the NuGet
    // runtime build dir; clang picks it up via the *.s glob, builds it,
    // then we delete the source and rebuild to verify the .obj is removed.
    // ==================================================================
    [Fact, TestPriority(10)]
    public void T10_AsmOrphanCleanup_RemovesStaleObject()
    {
        string asmDir = Path.GetDirectoryName(_fixture.AsmFile)!;
        string tempAsm = Path.Combine(asmDir, "cache_test_orphan.s");

        // Self-contained: a unique section + global label, no external refs.
        File.WriteAllText(tempAsm,
            ".section .cache_test_orphan_data\n" +
            ".global cache_test_orphan_marker_sym\n" +
            "cache_test_orphan_marker_sym:\n" +
            ".byte 0x42\n");

        try
        {
            BuildResult result = _fixture.Build();
            Assert.True(result.Success, $"Build with temp ASM file failed:\n{result.Output}");

            string[] orphanObjs = Directory.GetFiles(_fixture.AsmObjDir, "cache_test_orphan-*.obj");
            Assert.NotEmpty(orphanObjs);
        }
        finally
        {
            if (File.Exists(tempAsm))
            {
                File.Delete(tempAsm);
            }
        }

        BuildResult result2 = _fixture.Build();
        Assert.True(result2.Success, $"Rebuild after ASM deletion failed:\n{result2.Output}");

        string[] remaining = Directory.GetFiles(_fixture.AsmObjDir, "cache_test_orphan-*.obj");
        Assert.Empty(remaining);
    }

    // ==================================================================
    // TEST 11: ASM content-hash filename round trip.
    //
    // Edit asm → new content-hash filename + old orphan removed.
    // Revert  → original content-hash filename returns.
    // ==================================================================
    [Fact, TestPriority(11)]
    public void T11_AsmContentHash_RoundTrip()
    {
        string asmBaseName = Path.GetFileNameWithoutExtension(_fixture.AsmFile);
        string[] originalObjs = Directory.GetFiles(_fixture.AsmObjDir, $"{asmBaseName}-*.obj");
        Assert.NotEmpty(originalObjs);
        string originalObjName = Path.GetFileName(originalObjs[0]);

        using (IDisposable marker = _fixture.InjectMarker(_fixture.AsmFile, "asm"))
        {
            BuildResult result = _fixture.Build();
            Assert.True(result.Success, $"Build after ASM edit failed:\n{result.Output}");

            string[] modifiedObjs = Directory.GetFiles(_fixture.AsmObjDir, $"{asmBaseName}-*.obj");
            Assert.NotEmpty(modifiedObjs);
            string modifiedObjName = Path.GetFileName(modifiedObjs[0]);

            Assert.NotEqual(originalObjName, modifiedObjName);
            Assert.False(File.Exists(originalObjs[0]), "Original ASM object should be cleaned as orphan");
        }

        BuildResult result2 = _fixture.Build();
        Assert.True(result2.Success, $"Build after ASM revert failed:\n{result2.Output}");

        string[] revertedObjs = Directory.GetFiles(_fixture.AsmObjDir, $"{asmBaseName}-*.obj");
        Assert.NotEmpty(revertedObjs);
        Assert.Equal(originalObjName, Path.GetFileName(revertedObjs[0]));
    }

    // ==================================================================
    // TEST 12: CC content-hash filename round trip.
    //
    // Edit C  → new content-hash filename + old orphan removed.
    // Revert  → original content-hash filename returns.
    // ==================================================================
    [Fact, TestPriority(12)]
    public void T12_CCContentHash_RoundTrip()
    {
        string cBaseName = Path.GetFileNameWithoutExtension(_fixture.CFile);
        string[] originalObjs = Directory.GetFiles(_fixture.CObjDir, $"{cBaseName}-*.o");
        Assert.NotEmpty(originalObjs);
        string originalObjName = Path.GetFileName(originalObjs[0]);

        using (IDisposable marker = _fixture.InjectMarker(_fixture.CFile, "c"))
        {
            BuildResult result = _fixture.Build();
            Assert.True(result.Success, $"Build after C edit failed:\n{result.Output}");

            string[] modifiedObjs = Directory.GetFiles(_fixture.CObjDir, $"{cBaseName}-*.o");
            Assert.NotEmpty(modifiedObjs);
            string modifiedObjName = Path.GetFileName(modifiedObjs[0]);

            Assert.NotEqual(originalObjName, modifiedObjName);
            Assert.False(File.Exists(originalObjs[0]), "Original C object should be cleaned as orphan");
        }

        BuildResult result2 = _fixture.Build();
        Assert.True(result2.Success, $"Build after C revert failed:\n{result2.Output}");

        string[] revertedObjs = Directory.GetFiles(_fixture.CObjDir, $"{cBaseName}-*.o");
        Assert.NotEmpty(revertedObjs);
        Assert.Equal(originalObjName, Path.GetFileName(revertedObjs[0]));
    }

    // ==================================================================
    // TEST 13: Wipe intermediate dir, full clean rebuild, then verify
    //          all four caches hit on a no-change rebuild.
    // ==================================================================
    [Fact, TestPriority(13)]
    public void T13_CleanIntermediateRebuild_ThenCacheWorks()
    {
        if (Directory.Exists(_fixture.ObjDir))
        {
            Directory.Delete(_fixture.ObjDir, true);
        }

        BuildResult result = _fixture.Build();
        Assert.True(result.Success, $"Clean intermediate build failed:\n{result.Output}");
        Assert.True(File.Exists(_fixture.IsoFile), "ISO not produced after clean rebuild");
        Assert.DoesNotContain("cache hit", result.Stdout, StringComparison.OrdinalIgnoreCase);

        BuildResult result2 = _fixture.Build();
        Assert.True(result2.Success, $"No-change rebuild failed:\n{result2.Output}");
        AssertAllCacheHits(result2, "no-change after clean rebuild");
    }

    // ==================================================================
    // TEST 14: Feature switch flip -> ILC + linker + ISO rebuild.
    //          The managed assemblies are byte-identical, so the patcher stays
    //          cached; only the ILC response file changes (its runtimeknob
    //          arguments), and the ILC cache must key on it. ASM and CC are
    //          untouched. Flipping back rebuilds once more, then every step
    //          hits its cache again.
    // ==================================================================
    [Fact, TestPriority(14)]
    public void T14_FeatureSwitchChange_RebuildsIlc()
    {
        DateTime elfBefore = File.GetLastWriteTimeUtc(_fixture.ElfFile);
        DateTime isoBefore = File.GetLastWriteTimeUtc(_fixture.IsoFile);
        DateTime ilcBefore = File.GetLastWriteTimeUtc(_fixture.IlcOutput);
        DateTime ilcHashBefore = File.GetLastWriteTimeUtc(_fixture.IlcHashFile);
        Dictionary<string, DateTime> asmObjBefore = SnapshotDir(_fixture.AsmObjDir, "*.obj");
        Dictionary<string, DateTime> cObjBefore = SnapshotDir(_fixture.CObjDir, "*.o");

        Thread.Sleep(1100);
        BuildResult flipped = _fixture.Build("-p:CosmosEnableMouse=false");

        Assert.True(flipped.Success, $"Build with the mouse switched off failed:\n{flipped.Output}");

        // Nothing managed changed, so the patcher must not run; ILC must.
        Assert.Contains("Patcher cache hit", flipped.Stdout);
        Assert.Contains("[ILC] Compiling:", flipped.Stdout);
        Assert.NotEqual(ilcBefore, File.GetLastWriteTimeUtc(_fixture.IlcOutput));
        Assert.NotEqual(ilcHashBefore, File.GetLastWriteTimeUtc(_fixture.IlcHashFile));
        Assert.NotEqual(elfBefore, File.GetLastWriteTimeUtc(_fixture.ElfFile));
        Assert.NotEqual(isoBefore, File.GetLastWriteTimeUtc(_fixture.IsoFile));

        AssertSnapshotEqual(asmObjBefore, SnapshotDir(_fixture.AsmObjDir, "*.obj"), "ASM .obj after feature switch flip");
        AssertSnapshotEqual(cObjBefore, SnapshotDir(_fixture.CObjDir, "*.o"), "CC .o after feature switch flip");

        // Back to the default: the response file changes again, so ILC runs
        // again; a further build then hits every cache.
        BuildResult restored = _fixture.Build();
        Assert.True(restored.Success, $"Build with the mouse switched back on failed:\n{restored.Output}");
        Assert.Contains("[ILC] Compiling:", restored.Stdout);

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after feature switch revert");
    }

    // ==================================================================
    // TEST 15: A file shipped through isoFiles/ -> only the ISO rebuilds.
    //          Adding it, changing its bytes, renaming it (same bytes, so
    //          only the manifest of ISO paths tells) and removing it each
    //          rebuild the ISO with the patcher, ILC and linker cached, and
    //          iso_root follows every step. Then every cache hits again.
    // ==================================================================
    [Fact, TestPriority(15)]
    public void T15_IsoFilesChange_RebuildsIsoOnly()
    {
        string isoFilesDir = Path.Combine(_fixture.DevKernelDir, "isoFiles");
        bool createdIsoFilesDir = !Directory.Exists(isoFilesDir);
        string testDir = Path.Combine(isoFilesDir, "cache-test");
        string shipped = Path.Combine(testDir, "shipped.txt");
        string renamed = Path.Combine(testDir, "renamed.txt");
        string shippedOnIso = Path.Combine(_fixture.IsoRootDir, "cache-test", "shipped.txt");
        string renamedOnIso = Path.Combine(_fixture.IsoRootDir, "cache-test", "renamed.txt");

        try
        {
            Directory.CreateDirectory(testDir);
            File.WriteAllText(shipped, "first");
            AssertIsoOnlyRebuild("isoFiles file added");
            Assert.Equal("first", File.ReadAllText(shippedOnIso));

            File.WriteAllText(shipped, "second");
            AssertIsoOnlyRebuild("isoFiles file changed");
            Assert.Equal("second", File.ReadAllText(shippedOnIso));

            File.Move(shipped, renamed);
            AssertIsoOnlyRebuild("isoFiles file renamed");
            Assert.False(File.Exists(shippedOnIso), "the old name should leave iso_root");
            Assert.Equal("second", File.ReadAllText(renamedOnIso));
        }
        finally
        {
            Directory.Delete(createdIsoFilesDir ? isoFilesDir : testDir, true);
        }

        AssertIsoOnlyRebuild("isoFiles file removed");
        Assert.False(File.Exists(renamedOnIso), "a removed file should leave iso_root");

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after the isoFiles round trip");
    }

    // ==================================================================
    // TEST 16: A shipped file on /boot fails the build, naming the file,
    //          and leaves every cache as it was: once it is gone, every
    //          step hits.
    // ==================================================================
    [Fact, TestPriority(16)]
    public void T16_IsoFilesOnBoot_FailsTheBuild()
    {
        string isoFilesDir = Path.Combine(_fixture.DevKernelDir, "isoFiles");
        bool createdIsoFilesDir = !Directory.Exists(isoFilesDir);
        string bootDir = Path.Combine(isoFilesDir, "boot");
        string clash = Path.Combine(bootDir, "clash.txt");

        try
        {
            Directory.CreateDirectory(bootDir);
            File.WriteAllText(clash, "not the kernel");
            BuildResult result = _fixture.Build();

            Assert.False(result.Success, $"A file on /boot should fail the build:\n{result.Output}");
            Assert.Contains("clash.txt", result.Output);
            Assert.Contains("/boot and /EFI hold the kernel and the bootloader", result.Output);
        }
        finally
        {
            Directory.Delete(createdIsoFilesDir ? isoFilesDir : bootDir, true);
        }

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after the /boot clash is removed");
    }

    // ==================================================================
    // TEST 17: A plug in the kernel makes the kernel an input of the
    //          assembly it plugs. Adding one repatches that assembly with
    //          the kernel, an edit of the kernel then repatches both, and
    //          removing the plug repatches both once more.
    //          System.Private.CoreLib, which the plug does not touch, stays
    //          cached throughout.
    // ==================================================================
    private const string ConsolePlugSource = """
        using Cosmos.Build.API.Attributes;

        namespace DevKernel;

        [Plug("System.Console")]
        internal static class ConsoleImpl
        {
        }
        """;

    [Fact, TestPriority(17)]
    public void T17_KernelPlug_RepatchesItsTarget()
    {
        string[] kernelAndConsole = ["DevKernel.dll", "System.Console.dll"];
        DateTime coreLibBefore = File.GetLastWriteTimeUtc(_fixture.PatchedCoreLib);
        DateTime consoleBefore = File.GetLastWriteTimeUtc(_fixture.PatchedConsole);

        Thread.Sleep(1100);
        using (IDisposable plug = _fixture.AddFile("PatchCacheConsoleImpl.cs", ConsolePlugSource))
        {
            BuildResult added = _fixture.Build();
            Assert.True(added.Success, $"Build with a plug in the kernel failed:\n{added.Output}");
            Assert.Equal(kernelAndConsole, PatchedAssemblies(added));
            Assert.NotEqual(consoleBefore, File.GetLastWriteTimeUtc(_fixture.PatchedConsole));

            consoleBefore = File.GetLastWriteTimeUtc(_fixture.PatchedConsole);
            Thread.Sleep(1100);
            using (IDisposable marker = _fixture.InjectMarker(_fixture.DevKernelCs, "cs"))
            {
                BuildResult edited = _fixture.Build();
                Assert.True(edited.Success, $"Build after an edit of the plugging kernel failed:\n{edited.Output}");
                Assert.Equal(kernelAndConsole, PatchedAssemblies(edited));
                Assert.NotEqual(consoleBefore, File.GetLastWriteTimeUtc(_fixture.PatchedConsole));
            }
        }

        consoleBefore = File.GetLastWriteTimeUtc(_fixture.PatchedConsole);
        Thread.Sleep(1100);
        BuildResult removed = _fixture.Build();
        Assert.True(removed.Success, $"Build after the plug was removed failed:\n{removed.Output}");
        Assert.Equal(kernelAndConsole, PatchedAssemblies(removed));
        Assert.NotEqual(consoleBefore, File.GetLastWriteTimeUtc(_fixture.PatchedConsole));
        Assert.Equal(coreLibBefore, File.GetLastWriteTimeUtc(_fixture.PatchedCoreLib));

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after the kernel plug was removed");
    }

    // ==================================================================
    // TEST 18: Coverage switched on patches every assembly and writes the
    //          plug maps; a second coverage build patches them again, as
    //          instrumentation rewrites the patched outputs in place; and
    //          switched off, none of the instrumented outputs is kept.
    // ==================================================================
    [Fact, TestPriority(18)]
    public void T18_CoverageSwitch_RepatchesEveryAssembly()
    {
        string coreLibPlugMap = Path.Combine(_fixture.PatchedRefDir, "plug-map-System.Private.CoreLib.txt");
        File.Delete(coreLibPlugMap);

        BuildResult coverage = _fixture.Build("-p:CosmosCoverage=true");
        AssertEveryAssemblyPatched(coverage, "coverage switched on");
        Assert.True(File.Exists(coreLibPlugMap), $"No plug map was written for System.Private.CoreLib:\n{coverage.Output}");

        BuildResult again = _fixture.Build("-p:CosmosCoverage=true");
        AssertEveryAssemblyPatched(again, "second coverage build");

        BuildResult plain = _fixture.Build();
        AssertEveryAssemblyPatched(plain, "coverage switched off");

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after coverage was switched off");
    }

    // ==================================================================
    // TEST 19: A run of the patcher that fails fails the build, wherever
    //          it comes in the list, and the output it leaves is never
    //          reused. A directory where the patcher writes the kernel's
    //          PDB makes the kernel's run fail.
    // ==================================================================
    [Fact, TestPriority(19)]
    public void T19_FailedPatch_FailsTheBuild()
    {
        File.Delete(_fixture.PatchedKernelPdb);
        Directory.CreateDirectory(_fixture.PatchedKernelPdb);
        try
        {
            using IDisposable marker = _fixture.InjectMarker(_fixture.DevKernelCs, "cs");
            AssertKernelPatchFailed(_fixture.Build(), "the kernel alone to patch");
        }
        finally
        {
            Directory.Delete(_fixture.PatchedKernelPdb);
        }

        // The kernel is back to the bytes whose key was recorded before the
        // failed run; that run dropped the key, so the kernel is patched again
        // instead of keeping what the failed run left.
        BuildResult recovered = _fixture.Build();
        Assert.True(recovered.Success, $"Build after the failed patch failed:\n{recovered.Output}");
        Assert.Equal(["DevKernel.dll"], PatchedAssemblies(recovered));

        // Every assembly to patch: the kernel's run comes first and the runs
        // after it succeed, which must not hide its failure.
        File.Delete(_fixture.PatcherHashFile);
        File.Delete(_fixture.PatchedKernelPdb);
        Directory.CreateDirectory(_fixture.PatchedKernelPdb);
        try
        {
            AssertKernelPatchFailed(_fixture.Build(), "every assembly to patch");
        }
        finally
        {
            Directory.Delete(_fixture.PatchedKernelPdb);
        }

        AssertEveryAssemblyPatched(_fixture.Build(), "after the second failed patch");

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after a failed patch");
    }

    // ==================================================================
    // TEST 20: The flags of the C sources change, the sources do not ->
    //          every C object is compiled again under another name, and the
    //          patcher, ILC and ASM stay cached. Back to the default flags,
    //          the original names return.
    // ==================================================================
    [Fact, TestPriority(20)]
    public void T20_CFlagsChange_RebuildsCCOnly()
    {
        DateTime ilcBefore = File.GetLastWriteTimeUtc(_fixture.IlcOutput);
        DateTime elfBefore = File.GetLastWriteTimeUtc(_fixture.ElfFile);
        DateTime isoBefore = File.GetLastWriteTimeUtc(_fixture.IsoFile);
        Dictionary<string, DateTime> asmObjBefore = SnapshotDir(_fixture.AsmObjDir, "*.obj");
        string[] cNamesBefore = [.. SnapshotDir(_fixture.CObjDir, "*.o").Keys.Order()];
        Assert.NotEmpty(cNamesBefore);

        Thread.Sleep(1100);
        BuildResult changed = _fixture.Build("\"-p:CCCompilerFlags=-O1 -fno-stack-protector -nostdinc -fno-builtin\"");

        Assert.True(changed.Success, $"Build with other C flags failed:\n{changed.Output}");
        Assert.Contains("Patcher cache hit", changed.Stdout);
        Assert.Contains("ILC cache hit", changed.Stdout);
        Assert.Equal(ilcBefore, File.GetLastWriteTimeUtc(_fixture.IlcOutput));
        AssertSnapshotEqual(asmObjBefore, SnapshotDir(_fixture.AsmObjDir, "*.obj"), "ASM .obj after a C flags change");

        string[] cNamesChanged = [.. SnapshotDir(_fixture.CObjDir, "*.o").Keys.Order()];
        Assert.Equal(cNamesBefore.Length, cNamesChanged.Length);
        Assert.Empty(cNamesBefore.Intersect(cNamesChanged));
        Assert.NotEqual(elfBefore, File.GetLastWriteTimeUtc(_fixture.ElfFile));
        Assert.NotEqual(isoBefore, File.GetLastWriteTimeUtc(_fixture.IsoFile));

        BuildResult restored = _fixture.Build();
        Assert.True(restored.Success, $"Build with the default C flags failed:\n{restored.Output}");
        Assert.Equal(cNamesBefore, SnapshotDir(_fixture.CObjDir, "*.o").Keys.Order());

        BuildResult verify = _fixture.Build();
        Assert.True(verify.Success, $"Verify build failed:\n{verify.Output}");
        AssertAllCacheHits(verify, "after the C flags round trip");
    }
}
