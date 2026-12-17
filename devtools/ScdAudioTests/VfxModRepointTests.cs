using Xunit;
using System.Text;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using F = ScdAudioTests.DanceFixtures;

namespace ScdAudioTests;

/// <summary>Pointing other mods' effects at the saved sound path, on fake Penumbra roots.</summary>
public sealed class VfxModRepointTests : IDisposable
{
    private const string Loop = "sound/bpmloop.scd";
    private const string Dam = "sound/dam.scd";
    private const string Lolo = "sound/lolo.scd";
    private const string Start = "sound/bpmstart.scd";
    private const string Mine = "sound/bpmsolona.scd";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "vrp-" + Guid.NewGuid().ToString("N"));
    private readonly string _backup = Path.Combine(Path.GetTempPath(), "vrp-bak-" + Guid.NewGuid().ToString("N"));
    private readonly string _songs = "vrp-songs-" + Guid.NewGuid().ToString("N");

    private static readonly string[] Stock = { Loop, Dam, Lolo };

    public VfxModRepointTests()
    {
        Directory.CreateDirectory(_root);
        SongsMod(Mine);
    }

    public void Dispose()
    {
        foreach (string dir in new[] { _root, _backup })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- fixtures ----------------------------------------------------------------------------

    private static byte[] Fx(params string[] sounds) =>
        F.Avfx(emitters: sounds.Select(s => F.Emitter(s)).ToArray());

    private string Mod(string name, params (string Rel, byte[] Bytes)[] files) =>
        F.WriteMod(Path.Combine(_root, name),
            files.Select(f => ("vfx/game/" + f.Rel, f.Rel, (byte[]?)f.Bytes)).ToArray());

    private string SoundsMod(string name, string key, params (string Rel, byte[] Bytes)[] files) =>
        F.WriteMod(Path.Combine(_root, name),
            files.Select(f => ("vfx/game/" + f.Rel, f.Rel, (byte[]?)f.Bytes)).ToArray(),
            ("Songs", "A", new (string, string, byte[]?)[] { (key, "music/a.scd", new byte[] { 1, 2, 3 }) }));

    private void SongsMod(string key) => SoundsMod(_songs, key);

    private string P(string mod, string rel) => Path.Combine(_root, mod, rel.Replace('/', '\\'));

    private List<RepointMod> Find(string target = Mine) =>
        SoundPathRepoint.FindRepointMods(_root, _songs, target, SoundPathRepoint.CandidatePaths(Stock, target));

    private RepointPlan Plan(params string[] names) => PlanFor(Mine, names);

    private RepointPlan PlanFor(string target, params string[] names) =>
        SoundPathRepoint.BuildRepointPlan(_root, _songs, target, SoundPathRepoint.CandidatePaths(Stock, target), names);

    private SoundPathRenameResult Apply(RepointPlan plan, Func<string, PenumbraApi.ApiResult>? reload = null,
        Action<AvfxHit, byte[]>? observe = null) =>
        SoundPathRepoint.ApplyRepoint(plan, reload ?? (_ => PenumbraApi.ApiResult.Success), _backup, observe);

    private static string ModOf(AvfxHit hit, string root) =>
        Path.GetRelativePath(root, hit.FullPath).Split(Path.DirectorySeparatorChar)[0];

    // ---- discovery -----------------------------------------------------------------------------

    // [AC-vfx-mod-repoint-1]
    [Fact]
    public void Find_SplitVfxMod_ListedWithPathAndCount()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop, Start)), ("vfx/b.avfx", Fx(Loop)));

        var mod = Assert.Single(Find());
        Assert.Equal("fx", mod.Name);
        Assert.Equal(new[] { Loop }, mod.RequestedPaths);
        Assert.Equal(2, mod.RefCount);
        Assert.True(mod.Selectable);
    }

    // [AC-vfx-mod-repoint-1]
    [Fact]
    public void CandidatePaths_StockMinusSaved()
    {
        Assert.Equal(new[] { Loop, Dam, Lolo }, SoundPathRepoint.CandidatePaths(Stock, Mine));
        Assert.Equal(new[] { Dam, Lolo }, SoundPathRepoint.CandidatePaths(Stock, "SOUND/BPMLOOP.SCD"));
    }

    // [AC-vfx-mod-repoint-1]
    [Fact]
    public void Settings_StockBaselineScdKeys_AreTheThreeDefaults() =>
        Assert.Equal(new[] { Loop, Dam, Lolo }, Settings.StockBaselineScdKeys);

    // [AC-vfx-mod-repoint-1] [EDGE-vfx-mod-repoint-3]
    [Fact]
    public void Find_BpmStartOnlyMod_NotListed()
    {
        Mod("start-only", ("vfx/a.avfx", Fx(Start, "sound/vfx/boom.scd")));
        Assert.Empty(Find());
    }

    // [AC-vfx-mod-repoint-3]
    [Fact]
    public void Find_ModRedirectingSounds_DisabledOwnsSounds()
    {
        SoundsMod("music", Loop, ("vfx/a.avfx", Fx(Loop)));
        var mod = Assert.Single(Find());
        Assert.Equal(RepointBlock.OwnsSounds, mod.Block);
        Assert.False(mod.Selectable);
    }

    // [AC-vfx-mod-repoint-3]
    [Fact]
    public void Plan_ModRedirectingSounds_Refused()
    {
        SoundsMod("music", Loop, ("vfx/a.avfx", Fx(Loop)));
        var plan = Plan("music");
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Errors, e => e.Contains("sound files of its own"));
    }

    private void TmbBlocked(string name)
    {
        string dir = Mod(name, ("vfx/a.avfx", Fx(Loop)));
        File.WriteAllBytes(Path.Combine(dir, "a.tmb"), Encoding.ASCII.GetBytes("TMLB....sound/bpmloop.scd\0"));
    }

    // [AC-vfx-mod-repoint-3]
    [Fact]
    public void Find_TmbNamesPath_DisabledAnimationFiles()
    {
        TmbBlocked("anim");
        Assert.Equal(RepointBlock.AnimationFiles, Assert.Single(Find()).Block);
    }

    // [AC-vfx-mod-repoint-3]
    [Fact]
    public void Plan_TmbNamesPath_Refused()
    {
        TmbBlocked("anim");
        Assert.Contains(Plan("anim").Errors, e => e.Contains("animation files"));
    }

    // [AC-vfx-mod-repoint-3]
    [Fact]
    public void Find_PapNamesOnlyAvfxPath_NotBlocked()
    {
        string dir = Mod("v645", ("vfx/a.avfx", Fx(Loop)));
        File.WriteAllBytes(Path.Combine(dir, "dance.pap"),
            F.SyntheticPap(1, ("C063", "vfx/bpmloop-others.avfx")));
        var mod = Assert.Single(Find());
        Assert.Equal(RepointBlock.None, mod.Block);
    }

    // [AC-vfx-mod-repoint-3] [EDGE-vfx-mod-repoint-4]
    [Fact]
    public void Find_DamToBpmsolona_LengthMismatch()
    {
        Mod("dam-fx", ("vfx/a.avfx", Fx(Dam)));
        Mod("mixed-fx", ("vfx/a.avfx", Fx(Loop, Dam)));
        var found = Find();
        Assert.Equal(RepointBlock.LengthMismatch, found.Single(m => m.Name == "dam-fx").Block);
        Assert.Equal(RepointBlock.LengthMismatch, found.Single(m => m.Name == "mixed-fx").Block);
        Assert.Contains(Plan("mixed-fx").Errors, e => e.Contains("length"));
    }

    // [EDGE-vfx-mod-repoint-5]
    [Fact]
    public void Apply_TwoFittingCandidates_BothPatched()
    {
        const string target = "sound/dj1.scd"; // 13 chars: the dam/lolo bucket
        SongsMod(target);
        Mod("both", ("vfx/a.avfx", Fx(Lolo, Dam)));

        var plan = PlanFor(target, "both");
        Assert.True(plan.CanApply, string.Join("\n", plan.Errors));
        Assert.True(Apply(plan).Succeeded);

        var sounds = AvfxSoundPath.RequestedSounds(File.ReadAllBytes(P("both", "vfx/a.avfx")));
        Assert.Equal(new[] { target }, sounds);
    }

    // [EDGE-vfx-mod-repoint-1]
    [Fact]
    public void Find_SavedIsBpmloop_OnlyOtherStockListed()
    {
        SongsMod(Loop);
        Mod("on-loop", ("vfx/a.avfx", Fx(Loop)));
        Mod("on-lolo", ("vfx/a.avfx", Fx(Lolo)));
        var found = Find(Loop);
        Assert.Equal(new[] { "on-lolo" }, found.Select(m => m.Name));
    }

    // [EDGE-vfx-mod-repoint-6]
    [Fact]
    public void Find_ModOnSavedAndStock_ListedAndOnlyStockPatched()
    {
        Mod("half", ("vfx/a.avfx", Fx(Mine, Loop)));
        var mod = Assert.Single(Find());
        Assert.Equal(new[] { Loop }, mod.RequestedPaths);
        Assert.Equal(1, mod.RefCount);

        Assert.True(Apply(Plan("half")).Succeeded);
        var bytes = File.ReadAllBytes(P("half", "vfx/a.avfx"));
        Assert.Equal(2, AvfxSoundPath.FindReferences(bytes, Mine).Count);
        Assert.Empty(AvfxSoundPath.FindReferences(bytes, Loop));
    }

    // [EDGE-vfx-mod-repoint-7]
    [Fact]
    public void Find_LiteralOnly_NotListed()
    {
        Mod("literal", ("vfx/a.avfx", F.Avfx(raw: new[] { Loop })));
        Assert.Empty(Find());
    }

    // [EDGE-vfx-mod-repoint-7]
    [Fact]
    public void Find_ValidPlusStrayLiteral_SuspectReported()
    {
        Mod("stray", ("vfx/a.avfx", F.Avfx(raw: new[] { Loop }, emitters: new[] { F.Emitter(Loop) })));
        var mod = Assert.Single(Find());
        Assert.Single(mod.SuspectFiles);
        Assert.Single(Plan("stray").SuspectFiles);
    }

    // [EDGE-vfx-mod-repoint-8]
    [Fact]
    public void Find_LockedAvfx_SuspectAndScanContinues()
    {
        Mod("locked", ("vfx/a.avfx", Fx(Loop)), ("vfx/b.avfx", Fx(Loop)));
        using var hold = new FileStream(P("locked", "vfx/b.avfx"), FileMode.Open, FileAccess.Read, FileShare.None);
        var mod = Assert.Single(Find());
        Assert.Equal(1, mod.RefCount);
        Assert.Contains(mod.SuspectFiles, f => f.EndsWith("b.avfx"));
    }

    // [EDGE-vfx-mod-repoint-9]
    [Fact]
    public void Find_MissingRoot_Empty()
    {
        Assert.Empty(SoundPathRepoint.FindRepointMods(Path.Combine(_root, "nope"), _songs, Mine, new[] { Loop }));
        Assert.Empty(SoundPathRepoint.FindRepointMods("", _songs, Mine, new[] { Loop }));
    }

    // [AC-vfx-mod-repoint-11]
    [Fact]
    public void Find_SortedByRefCountDesc_TickableFirst()
    {
        Mod("Small", ("vfx/a.avfx", Fx(Loop)));
        Mod("Big", ("vfx/a.avfx", Fx(Loop, Loop)), ("vfx/b.avfx", Fx(Loop, Loop)), ("vfx/c.avfx", Fx(Loop, Loop)));
        SoundsMod("Music", Loop, ("vfx/a.avfx", Fx(Enumerable.Repeat(Loop, 10).ToArray())));

        var found = Find();
        Assert.Equal(new[] { "Big", "Small", "Music" }, found.Select(m => m.Name));
        Assert.Equal(new[] { 6, 1, 10 }, found.Select(m => m.RefCount));
    }

    // [AC-vfx-mod-repoint-1]
    [Fact]
    public void RequestedSoundRefs_MatchesFindReferencesPerPath()
    {
        var bytes = Fx(Loop, Start, Loop, "sound/vfx/x.scd");
        var all = AvfxSoundPath.RequestedSoundRefs(bytes);
        foreach (string path in new[] { Loop, Start, "sound/vfx/x.scd" })
            Assert.Equal(AvfxSoundPath.FindReferences(bytes, path),
                all.Where(r => r.Path == path).Select(r => r.Ref).ToList());
        Assert.Equal(4, all.Count);
    }

    // ---- regression for the shared scanner -----------------------------------------------------

    // [AC-vfx-mod-repoint-9]
    [Fact]
    public void ScanForAvfx_SinglePath_UnchangedHitsAndSuspects()
    {
        string dir = Mod("reg", ("vfx/a.avfx", Fx(Loop, Start)),
            ("vfx/b.avfx", F.Avfx(raw: new[] { Loop }, emitters: new[] { F.Emitter(Loop) })),
            ("vfx/c.avfx", Fx(Start)));

        var suspects = new List<string>();
        var hits = SoundPathRename.ScanForAvfx(dir, Loop, suspects);

        Assert.Equal(new[] { "a.avfx", "b.avfx" }, hits.Select(h => Path.GetFileName(h.FullPath)).OrderBy(n => n));
        foreach (var hit in hits)
            Assert.Equal(AvfxSoundPath.FindReferences(File.ReadAllBytes(hit.FullPath), Loop), hit.Refs);
        Assert.Equal(new[] { "b.avfx" }, suspects.Select(Path.GetFileName));
    }

    // [AC-vfx-mod-repoint-9]
    [Fact]
    public void ScanForAvfx_LeadingSlashField_SuspectNotHit()
    {
        string dir = Mod("slash", ("vfx/a.avfx", Fx("/" + Loop)));
        var suspects = new List<string>();
        Assert.Empty(SoundPathRename.ScanForAvfx(dir, Loop, suspects));
        Assert.Single(suspects);
        Assert.Empty(Find());
    }

    // [AC-vfx-mod-repoint-9]
    [Fact]
    public void FindLiteralOffsets_SpanImpl_SameResultsIncludingOverlaps()
    {
        Assert.Equal(new[] { 0, 1, 2 }, AvfxSoundPath.FindLiteralOffsets(Encoding.ASCII.GetBytes("aaaaa"), "aaa"));
        Assert.Equal(new[] { 0 }, AvfxSoundPath.FindLiteralOffsets(Encoding.ASCII.GetBytes("abc--"), "abc"));
        Assert.Equal(new[] { 2 }, AvfxSoundPath.FindLiteralOffsets(Encoding.ASCII.GetBytes("--abc"), "abc"));
        Assert.Empty(AvfxSoundPath.FindLiteralOffsets(Encoding.ASCII.GetBytes("-----"), "abc"));
        Assert.Empty(AvfxSoundPath.FindLiteralOffsets(Encoding.ASCII.GetBytes("abc"), ""));
        Assert.Empty(AvfxSoundPath.FindLiteralOffsets(null!, "abc"));
    }

    // ---- planning ------------------------------------------------------------------------------

    // [AC-vfx-mod-repoint-2] [EDGE-vfx-mod-repoint-2]
    [Fact]
    public void Apply_ConfiguredModUntouched()
    {
        string songs = SoundsMod(_songs, Mine, ("vfx/a.avfx", Fx(Loop)));
        Mod("fx", ("vfx/a.avfx", Fx(Loop)));
        byte[] avfxBefore = File.ReadAllBytes(Path.Combine(songs, "vfx", "a.avfx"));
        byte[] metaBefore = File.ReadAllBytes(Path.Combine(songs, "meta.json"));

        Assert.DoesNotContain(Find(), m => m.Name == _songs);
        Assert.Contains(Plan(_songs).Errors, e => e.Contains("is the mod this app is set to"));

        Assert.True(Apply(Plan("fx")).Succeeded);
        Assert.Equal(avfxBefore, File.ReadAllBytes(Path.Combine(songs, "vfx", "a.avfx")));
        Assert.Equal(metaBefore, File.ReadAllBytes(Path.Combine(songs, "meta.json")));
    }

    // [EDGE-vfx-mod-repoint-11]
    [Fact]
    public void Plan_ModDeleted_Error()
    {
        Mod("gone", ("vfx/a.avfx", Fx(Loop)));
        Directory.Delete(Path.Combine(_root, "gone"), recursive: true);
        Assert.Contains(Plan("gone").Errors, e => e.Contains("no longer"));
    }

    // [EDGE-vfx-mod-repoint-11]
    [Fact]
    public void Plan_ModNoLongerRequests_Error()
    {
        Mod("moved", ("vfx/a.avfx", Fx(Start)));
        Assert.Contains(Plan("moved").Errors, e => e.Contains("no longer"));
    }

    // [AC-vfx-mod-repoint-1]
    [Fact]
    public void Find_FolderWithoutMeta_NotListed()
    {
        // A loose folder holding a whole pack (with songs of its own) is not a mod.
        SoundsMod(Path.Combine("Old Packs", "Other DJ Pack"), Loop, ("vfx/a.avfx", Fx(Loop)));
        Assert.True(Directory.Exists(Path.Combine(_root, "Old Packs")));
        Assert.DoesNotContain(Find(), m => m.Name == "Old Packs");
    }

    // [EDGE-vfx-mod-repoint-12]
    [Fact]
    public void Plan_UnsafeName_Error()
    {
        // A real mod just outside the root: only the name check can refuse it.
        string outside = Path.Combine(Path.GetTempPath(), "vrp-outside-" + Guid.NewGuid().ToString("N"));
        try
        {
            F.WriteMod(outside, new (string, string, byte[]?)[] { ("vfx/game/a.avfx", "vfx/a.avfx", Fx(Loop)) });
            foreach (string name in new[] { "..\\" + Path.GetFileName(outside), "a/b", ".." })
            {
                var plan = Plan(name);
                Assert.Contains(plan.Errors, e => e.Contains("is not a mod folder"));
                Assert.Empty(plan.Mods);
            }
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    // [EDGE-vfx-mod-repoint-12]
    [Fact]
    public void Plan_DuplicateNamesDifferingInCase_ScannedOnce()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop)));
        var plan = Plan("fx", "FX");
        Assert.True(plan.CanApply, string.Join("\n", plan.Errors));
        Assert.Single(plan.Mods);
        Assert.True(Apply(plan).Succeeded);
    }

    // [AC-vfx-mod-repoint-3]
    [Fact]
    public void Find_OwnsSoundsAndTmb_ReportsOwnsSounds()
    {
        string dir = SoundsMod("both", Loop, ("vfx/a.avfx", Fx(Loop)));
        File.WriteAllBytes(Path.Combine(dir, "a.tmb"), Encoding.ASCII.GetBytes("TMLB....sound/bpmloop.scd\0"));
        Assert.Equal(RepointBlock.OwnsSounds, Assert.Single(Find()).Block);
    }

    // [AC-vfx-mod-repoint-3]
    [Fact]
    public void Find_TmbAndLengthMismatch_ReportsAnimationFiles()
    {
        string dir = Mod("both", ("vfx/a.avfx", Fx(Loop, Dam)));
        File.WriteAllBytes(Path.Combine(dir, "a.tmb"), Encoding.ASCII.GetBytes("TMLB....sound/bpmloop.scd\0"));
        Assert.Equal(RepointBlock.AnimationFiles, Assert.Single(Find()).Block);
    }

    // [AC-vfx-mod-repoint-4]
    [Fact]
    public void Apply_PlanWithErrors_NothingWrittenNoBackup()
    {
        SoundsMod("music", Loop, ("vfx/a.avfx", Fx(Loop)));
        byte[] before = File.ReadAllBytes(P("music", "vfx/a.avfx"));
        var plan = Plan("music");
        Assert.False(plan.CanApply);

        var result = Apply(plan);

        Assert.False(result.Succeeded);
        Assert.Contains("sound files of its own", result.Error);
        Assert.Equal(before, File.ReadAllBytes(P("music", "vfx/a.avfx")));
        Assert.False(Directory.Exists(_backup));
    }

    // [EDGE-vfx-mod-repoint-12]
    [Fact]
    public void Plan_NoSelection_Error() =>
        Assert.Contains("No mods were selected.", Plan().Errors);

    // [AC-vfx-mod-repoint-5] [EDGE-vfx-mod-repoint-16]
    [Fact]
    public void Plan_TargetSupplied_FalseWhenSongsModLacksKey()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop)));
        Assert.True(Plan("fx").TargetSupplied);

        SongsMod("sound/bpmother.scd");
        var plan = Plan("fx");
        Assert.False(plan.TargetSupplied);
        Assert.True(plan.CanApply);
    }

    // [AC-vfx-mod-repoint-5]
    [Fact]
    public void Plan_SuspectsUnioned()
    {
        Mod("s1", ("vfx/a.avfx", F.Avfx(raw: new[] { Loop }, emitters: new[] { F.Emitter(Loop) })));
        Mod("s2", ("vfx/a.avfx", F.Avfx(raw: new[] { Loop }, emitters: new[] { F.Emitter(Loop) })));
        var plan = Plan("s1", "s2");
        Assert.Equal(2, plan.SuspectFiles.Count);
        Assert.Equal(2, plan.RefCount);
    }

    // ---- applying ------------------------------------------------------------------------------

    // [AC-vfx-mod-repoint-2] [EDGE-vfx-mod-repoint-3]
    [Fact]
    public void Apply_RepointsStockRefs_LeavesOtherSoundsAndLength()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop, Start, Loop)), ("vfx/b.avfx", Fx(Loop)));
        long lengthBefore = new FileInfo(P("fx", "vfx/a.avfx")).Length;

        var result = Apply(Plan("fx"));

        Assert.True(result.Succeeded, result.Error);
        var bytes = File.ReadAllBytes(P("fx", "vfx/a.avfx"));
        Assert.Equal(2, AvfxSoundPath.FindReferences(bytes, Mine).Count);
        var sounds = AvfxSoundPath.RequestedSounds(bytes);
        Assert.DoesNotContain(Loop, sounds);
        Assert.Contains(Start, sounds);
        Assert.Equal(lengthBefore, bytes.Length);
        Assert.Equal(2, result.AvfxPatched);
        Assert.Equal(new[] { "fx" }, result.CompanionsPatched);
        Assert.Equal(0, result.OptionKeysRenamed);
    }

    // [AC-vfx-mod-repoint-4]
    [Fact]
    public void Apply_BacksUpOriginalBytesFirst()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop)));
        byte[] original = File.ReadAllBytes(P("fx", "vfx/a.avfx"));

        var result = Apply(Plan("fx"));

        string owner = Path.Combine(_backup, "avfx", PenumbraMeta.SnapshotFolderNameForMod(_songs));
        string stamp = Assert.Single(Directory.GetDirectories(owner));
        Assert.Equal(stamp, result.BackupFolder);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(stamp, "fx", "vfx", "a.avfx")));
        Assert.False(Directory.Exists(Path.Combine(Playlist.BackupDir, "avfx", PenumbraMeta.SnapshotFolderNameForMod(_songs))));
    }

    // [AC-vfx-mod-repoint-4] [EDGE-vfx-mod-repoint-14] [EDGE-vfx-mod-repoint-32]
    [Fact]
    public void Apply_SecondModReadOnly_FirstWrittenThenRestored()
    {
        Mod("A-fx", ("vfx/x.avfx", Fx(Loop)));
        Mod("B-fx", ("vfx/b.avfx", Fx(Loop)));
        string aPath = P("A-fx", "vfx/x.avfx");
        byte[] aOriginal = File.ReadAllBytes(aPath);
        byte[] aPatched = (byte[])aOriginal.Clone();
        AvfxSoundPath.Patch(aPatched, AvfxSoundPath.FindReferences(aPatched, Loop), Mine);
        Assert.NotEqual(aOriginal, aPatched);

        var plan = Plan("B-fx", "A-fx");
        File.SetAttributes(P("B-fx", "vfx/b.avfx"), FileAttributes.ReadOnly);

        // Records only: an assert in here would be caught as a write failure.
        var observed = new List<string>();
        bool aWasPatchedWhenBReached = false;
        var result = Apply(plan, observe: (hit, _) =>
        {
            string mod = ModOf(hit, _root);
            observed.Add(Path.Combine(mod, hit.RelativePath));
            if (mod == "B-fx")
                aWasPatchedWhenBReached = File.ReadAllBytes(aPath).SequenceEqual(aPatched);
        });

        Assert.Equal(new[] { Path.Combine("A-fx", "vfx", "x.avfx"), Path.Combine("B-fx", "vfx", "b.avfx") }, observed);
        Assert.True(aWasPatchedWhenBReached);
        Assert.False(result.Succeeded);
        // B's restore fails, so the error must not claim a full rollback.
        Assert.Contains("rolled back except the files listed below", result.Error);
        Assert.Equal(aOriginal, File.ReadAllBytes(aPath));
        Assert.Equal(aOriginal, File.ReadAllBytes(Path.Combine(result.BackupFolder!, "A-fx", "vfx", "x.avfx")));
        string warning = Assert.Single(result.Warnings, w => w.Contains("Could not restore"));
        Assert.Contains(Path.Combine("vfx", "b.avfx"), warning);
        Assert.DoesNotContain(Path.Combine("vfx", "x.avfx"), warning);
    }

    // [EDGE-vfx-mod-repoint-32]
    [Fact]
    public void Apply_TargetOrder_ModNameThenRelativePath()
    {
        foreach (string name in new[] { "b", "A", "c" })
            Mod(name, ("z.avfx", Fx(Loop)), ("a/y.avfx", Fx(Loop)));

        var observed = new List<string>();
        var result = Apply(Plan("c", "b", "A"),
            observe: (hit, _) => observed.Add(ModOf(hit, _root) + "/" + hit.RelativePath.Replace('\\', '/')));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(new[] { "A/a/y.avfx", "A/z.avfx", "b/a/y.avfx", "b/z.avfx", "c/a/y.avfx", "c/z.avfx" }, observed);
    }

    // [EDGE-vfx-mod-repoint-15]
    [Fact]
    public void Apply_BackupFails_NothingWritten()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop)));
        byte[] before = File.ReadAllBytes(P("fx", "vfx/a.avfx"));
        File.WriteAllText(_backup, "a file where the backup folder should go");
        try
        {
            var result = SoundPathRepoint.ApplyRepoint(Plan("fx"), _ => PenumbraApi.ApiResult.Success, _backup);
            Assert.False(result.Succeeded);
            Assert.Contains("could not be backed up", result.Error);
            Assert.Equal(before, File.ReadAllBytes(P("fx", "vfx/a.avfx")));
        }
        finally
        {
            File.Delete(_backup);
        }
    }

    // [EDGE-vfx-mod-repoint-13]
    [Fact]
    public void Apply_FileChangedAfterPlan_RolledBack()
    {
        Mod("A", ("vfx/a.avfx", Fx(Loop)));
        Mod("B", ("vfx/b.avfx", Fx(Loop)));
        var plan = Plan("A", "B");

        string b = P("B", "vfx/b.avfx");
        File.WriteAllBytes(b, new byte[] { 0 }.Concat(File.ReadAllBytes(b)).ToArray());
        var snapshot = new[] { P("A", "vfx/a.avfx"), b }.ToDictionary(f => f, File.ReadAllBytes);

        var result = Apply(plan);

        Assert.False(result.Succeeded);
        Assert.Contains("rolled back", result.Error);
        foreach (var (file, bytes) in snapshot)
            Assert.Equal(bytes, File.ReadAllBytes(file));
    }

    // [EDGE-vfx-mod-repoint-13]
    [Fact]
    public void Apply_FileGrewAfterPlan_RolledBack()
    {
        Mod("A", ("vfx/a.avfx", Fx(Loop)));
        var plan = Plan("A");
        string a = P("A", "vfx/a.avfx");
        File.WriteAllBytes(a, File.ReadAllBytes(a).Concat(new byte[] { 0 }).ToArray());
        byte[] snapshot = File.ReadAllBytes(a);

        var result = Apply(plan);

        Assert.False(result.Succeeded);
        Assert.Contains("every change was rolled back", result.Error);
        Assert.Equal(snapshot, File.ReadAllBytes(a));
    }

    // [EDGE-vfx-mod-repoint-17]
    [Fact]
    public void ReloadWarning_FailedWarns_NoAnswerAndSuccessQuiet()
    {
        Assert.Null(SoundPathRepoint.ReloadWarning("fx", PenumbraApi.ApiResult.Success));
        Assert.Null(SoundPathRepoint.ReloadWarning("fx", PenumbraApi.ApiResult.NoAnswer));
        Assert.Contains("fx", SoundPathRepoint.ReloadWarning("fx", PenumbraApi.ApiResult.Failed));
    }

    // [EDGE-vfx-mod-repoint-17]
    [Fact]
    public void Apply_ReloadFailed_WarningOnly()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop)));
        var result = Apply(Plan("fx"), _ => PenumbraApi.ApiResult.Failed);
        Assert.True(result.Succeeded);
        Assert.Contains(result.Warnings, w => w.Contains("'fx'"));
    }

    // [EDGE-vfx-mod-repoint-17]
    [Fact]
    public void Apply_ReloadNoAnswer_NoWarning()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop)));
        var result = Apply(Plan("fx"), _ => PenumbraApi.ApiResult.NoAnswer);
        Assert.True(result.Succeeded);
        Assert.Empty(result.Warnings);
    }

    // [EDGE-vfx-mod-repoint-17]
    [Fact]
    public void Apply_ReloadThrows_WarningOnly()
    {
        Mod("fx", ("vfx/a.avfx", Fx(Loop)));
        var result = Apply(Plan("fx"), _ => throw new InvalidOperationException("boom"));
        Assert.True(result.Succeeded);
        Assert.Contains(result.Warnings, w => w.Contains("'fx'") && w.Contains("boom"));
    }
}
