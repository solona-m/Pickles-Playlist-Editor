using Xunit;
using Newtonsoft.Json.Linq;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using F = ScdAudioTests.DanceFixtures;

namespace ScdAudioTests;

/// <summary>The DJ setup check: evaluator, scan cache, repoint fix and prompt flow, on fake Penumbra roots.</summary>
public sealed class DjSetupCheckTests : IDisposable
{
    private const string Loop = "sound/bpmloop.scd";
    private const string Dam = "sound/dam.scd";
    private const string Lolo = "sound/lolo.scd";
    private const string Mine = "sound/bpmsolona.scd";
    private static readonly string[] Stock = { Loop, Dam, Lolo };
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private readonly string _root = Path.Combine(Path.GetTempPath(), "djs-" + Guid.NewGuid().ToString("N"));
    private readonly string _backup = Path.Combine(Path.GetTempPath(), "djs-bak-" + Guid.NewGuid().ToString("N"));
    private readonly string _cacheFile;

    public DjSetupCheckTests()
    {
        Directory.CreateDirectory(_root);
        _cacheFile = Path.Combine(_root + "-cache", "scan.json");
    }

    public void Dispose()
    {
        foreach (string dir in new[] { _root, _backup, _root + "-cache" })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- fixtures ----------------------------------------------------------------------------

    private static byte[] Fx(params string[] sounds) => F.Avfx(emitters: sounds.Select(s => F.Emitter(s)).ToArray());

    private string Dir(string name) => Path.Combine(_root, name);

    private string Music(string name, string key, int songs = 2)
    {
        var options = Enumerable.Range(0, songs)
            .Select(i => ("Songs", "S" + i, new (string, string, byte[]?)[] { (key, $"music/{i}.scd", new byte[] { 1, 2, 3 }) }))
            .ToArray();
        return F.WriteMod(Dir(name), null, options);
    }

    private string Vfx(string name, string? version, string[]? tags, params (string Rel, byte[] Bytes)[] files)
    {
        string dir = F.WriteMod(Dir(name), files.Select(f => ("vfx/game/" + f.Rel, f.Rel, (byte[]?)f.Bytes)).ToArray());
        PatchMeta(dir, m =>
        {
            if (version != null) m["Version"] = version;
            if (tags != null) m["ModTags"] = new JArray(tags);
        });
        return dir;
    }

    private static void PatchMeta(string dir, Action<JObject> edit)
    {
        string meta = Path.Combine(dir, "meta.json");
        var m = JObject.Parse(File.ReadAllText(meta));
        edit(m);
        File.WriteAllText(meta, m.ToString());
    }

    private DjSetupInput Input(string mod, string key, IReadOnlyCollection<string>? extra = null, string dance = "") =>
        new(_root, mod, key, Stock, extra ?? Array.Empty<string>(), dance);

    private DjSetupScanCache Cache() => new(_cacheFile);

    private DjSetupResult Quick(DjSetupInput input, IReadOnlySet<string>? dismissed = null) =>
        DjSetupCheck.Evaluate(input, dismissed ?? None, DjSetupScope.Quick, null, CancellationToken.None);

    private DjSetupResult Deep(DjSetupInput input, DjSetupScanCache? cache = null, IReadOnlySet<string>? dismissed = null) =>
        DjSetupCheck.Evaluate(input, dismissed ?? None, DjSetupScope.Deep, cache, CancellationToken.None);

    private static void Touch(string file) => File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(5));

    // ---- evaluator: A and B ----------------------------------------------------------------------

    // [AC-dj-setup-check-1]
    [Fact]
    public void Quick_ConfiguredVfxMod_SuggestsMusicMod()
    {
        Vfx("DJ Pickles VFX", "6.5", new[] { "DJ", "VFX" }, ("vfx/a.avfx", Fx(Loop)));
        Music("Muzik", Loop, songs: 5);

        var issue = Assert.Single(Quick(Input("DJ Pickles VFX", Loop)).Issues);

        Assert.Equal(DjSetupIssueKind.ModHasNoSongs, issue.Kind);
        Assert.True(issue.LooksLikeVfx);
        Assert.True(issue.HasFix);
        Assert.Equal("Muzik", Path.GetFileName(issue.SuggestedMod!.FullPath));
        Assert.Equal(5, issue.SuggestedMod.SongCount);
        Assert.Equal(Loop, issue.KeyToSave);
    }

    // [AC-dj-setup-check-1] [EDGE-dj-setup-check-3] [EDGE-dj-setup-check-32]
    [Fact]
    public void SuggestMusicMod_ContainsSavedKeyFirst_ThenMostSongs_NeverConfigured()
    {
        Music("Big", Loop, songs: 9);
        Music("Mine", Mine, songs: 2);
        string configured = Music("Configured", Mine, songs: 20);
        var candidates = MusicModScan.FindCandidates(_root);

        var (pick, has) = DjSetupCheck.SuggestMusicMod(candidates, Mine, configured, c => PenumbraMeta.CollectScdKeys(c.FullPath));
        Assert.Equal("Mine", Path.GetFileName(pick!.FullPath));
        Assert.True(has);

        (pick, has) = DjSetupCheck.SuggestMusicMod(candidates, "sound/nobody.scd", configured, c => PenumbraMeta.CollectScdKeys(c.FullPath));
        Assert.Equal("Big", Path.GetFileName(pick!.FullPath));
        Assert.False(has);

        var quick = Assert.Single(Quick(Input(Path.GetFileName(EmptyMod("Empty")), Loop)).Issues);
        Assert.True(quick.OtherCandidates >= 2);
    }

    // [EDGE-dj-setup-check-32]
    [Fact]
    public void KeyToSaveOnSwitch_Cases()
    {
        var c = new MusicModCandidate("M", "M", Dir("M"), 3, Loop);
        Assert.Equal(Mine, DjSetupCheck.KeyToSaveOnSwitch(Mine, Stock, c, candidateHasSavedKey: true));
        Assert.Equal(Loop, DjSetupCheck.KeyToSaveOnSwitch(Mine, Stock, c, candidateHasSavedKey: false));
        Assert.Equal(Loop, DjSetupCheck.KeyToSaveOnSwitch(Dam, Stock, c, candidateHasSavedKey: true)); // stock never kept
    }

    private string EmptyMod(string name) => F.WriteMod(Dir(name), null);

    // [EDGE-dj-setup-check-2]
    [Fact]
    public void Quick_NoSongsNoCandidates_NoticeOnly()
    {
        EmptyMod("Lonely");
        var issue = Assert.Single(Quick(Input("Lonely", Loop)).Issues);
        Assert.Null(issue.SuggestedMod);
        Assert.False(issue.HasFix);
        Assert.Equal("nosongs|" + Dir("Lonely") + "|-", Assert.Single(issue.DismissKeys));
    }

    // [EDGE-dj-setup-check-4]
    [Fact]
    public void Quick_EmptyPlainMod_NotVfx()
    {
        EmptyMod("Plain");
        Music("Muzik", Loop);
        var issue = Assert.Single(Quick(Input("Plain", Loop)).Issues);
        Assert.False(issue.LooksLikeVfx);
        Assert.False(DjSetupCheck.LooksLikeVfxMod(Dir("Plain")));
    }

    // [EDGE-dj-setup-check-27]
    [Fact]
    public void ReadModStrict_CorruptMetaOrV3GroupOrDefaultMod_Unreadable_CountsFromParsedObjects()
    {
        string bad = EmptyMod("Bad");
        File.WriteAllText(Path.Combine(bad, "meta.json"), "{ not json");
        Assert.Equal(ModReadState.Unreadable, DjSetupCheck.ReadModStrict(bad));
        Assert.Empty(Quick(Input("Bad", Loop)).Issues);

        string v3 = Path.Combine(_root, "V3");
        Directory.CreateDirectory(v3);
        File.WriteAllText(Path.Combine(v3, "meta.json"), "{\"FileVersion\":3,\"Name\":\"V3\"}");
        File.WriteAllText(Path.Combine(v3, "default_mod.json"), "{\"Files\":{}}");
        File.WriteAllText(Path.Combine(v3, "group_001_songs.json"), "{\"Options\":[{\"Files\":{\"" + Loop + "\":\"a.scd\"}}]}");
        Assert.Equal(ModReadState.HasSongs, DjSetupCheck.ReadModStrict(v3));

        File.WriteAllText(Path.Combine(v3, "group_002_more.json"), "{ broken");
        Assert.Equal(ModReadState.Unreadable, DjSetupCheck.ReadModStrict(v3));
        File.Delete(Path.Combine(v3, "group_002_more.json"));
        File.WriteAllText(Path.Combine(v3, "default_mod.json"), "nope");
        Assert.Equal(ModReadState.Unreadable, DjSetupCheck.ReadModStrict(v3));

        Assert.Equal(ModReadState.NoSongs, DjSetupCheck.ReadModStrict(EmptyMod("Fine")));
    }

    // [AC-dj-setup-check-3]
    [Fact]
    public void Quick_KeyNotUsedBySongs_SuggestsMostUsed()
    {
        Music("Muzik", Loop, songs: 3);
        var issue = Assert.Single(Quick(Input("Muzik", Mine)).Issues);
        Assert.Equal(DjSetupIssueKind.KeyNotUsedBySongs, issue.Kind);
        Assert.Equal(Mine, issue.SavedKey);
        Assert.Equal(Loop, issue.SuggestedKey);
        Assert.True(issue.HasFix);
    }

    // [EDGE-dj-setup-check-20] [EDGE-dj-setup-check-25]
    [Fact]
    public void Quick_KeyNormalized_NoIssue()
    {
        Music("Muzik", Loop);
        Assert.Empty(Quick(Input("Muzik", "  Sound\\BPMLOOP.scd ")).Issues);
        Assert.Equal(Loop, PenumbraMeta.NormalizeScdKey("sound\\bpmloop.scd"));
    }

    // ---- evaluator: C and D ----------------------------------------------------------------------

    // [AC-dj-setup-check-6] [AC-dj-setup-check-7]
    [Fact]
    public void Deep_DjVfxOnStock_WhileKeyIsDjName_OffersWithVersionTargetCandidates()
    {
        Music("Muzik", Mine);
        Vfx("DJ Pickles Base DJ Mod V6", "6.586", new[] { "DJ" }, ("vfx/a.avfx", Fx(Loop)));

        var issue = Assert.Single(Deep(Input("Muzik", Mine)).Issues);

        Assert.Equal(DjSetupIssueKind.EffectsAskForOtherPath, issue.Kind);
        Assert.Equal(Mine, issue.Target);
        Assert.Equal(new[] { Loop, Dam, Lolo }, issue.CandidatePaths);
        var mod = Assert.Single(issue.Mods);
        Assert.Equal("DJ Pickles Base DJ Mod V6", mod.Folder);
        Assert.Equal("6.586", mod.Version);
        Assert.Equal(new[] { Loop }, mod.RequestedPaths);
        Assert.Equal($"fx|DJ Pickles Base DJ Mod V6|6.586|{Loop}|{Mine}", mod.DismissKey);
    }

    // [EDGE-dj-setup-check-5]
    [Fact]
    public void Deep_StockKey_NoIssueNothingRead()
    {
        Music("Muzik", Loop);
        Vfx("DJ Fx", "1", null, ("vfx/a.avfx", Fx(Dam)));
        var result = Deep(Input("Muzik", Loop), Cache());
        Assert.Empty(result.Issues);
        Assert.Empty(result.Rescanned);
        Assert.False(File.Exists(_cacheFile));
    }

    // [EDGE-dj-setup-check-6]
    [Fact]
    public void Deep_OwnsSoundsAnimationLength_NotOffered()
    {
        Music("Muzik", Mine);
        // owns sounds
        F.WriteMod(Dir("DJ Owns"), new[] { ("vfx/game/a.avfx", "vfx/a.avfx", (byte[]?)Fx(Loop)) },
            ("Songs", "A", new (string, string, byte[]?)[] { (Loop, "m.scd", new byte[] { 1 }) }));
        // .tmb names the requested path
        Vfx("DJ Anim", null, null, ("vfx/a.avfx", Fx(Loop)), ("chara/x.tmb", F.Tmb(("C063", Loop))));
        // a short path that can't hold the target
        Vfx("DJ Short", null, null, ("vfx/a.avfx", Fx(Dam)));

        var issues = Deep(Input("Muzik", Mine)).Issues;
        Assert.DoesNotContain(issues.SelectMany(i => i.Mods), m => m.Folder is "DJ Owns" or "DJ Anim" or "DJ Short");
        Assert.Equal(RepointBlock.LengthMismatch, SoundPathRepoint.Classify(0, 0, new[] { Dam }, Mine));
    }

    // [EDGE-dj-setup-check-7]
    [Fact]
    public void Deep_NonDjMod_NotOffered_NotRescannedUnlessDUndecided()
    {
        Music("Muzik", Mine);
        Vfx("Glamour Sparkles", null, null, ("vfx/a.avfx", Fx(Loop)));
        Vfx("DJ Pickles", null, null, ("vfx/b.avfx", Fx(Mine))); // asks for the key: D decided

        var result = Deep(Input("Muzik", Mine), Cache());
        Assert.Empty(result.Issues);
        Assert.DoesNotContain(Dir("Glamour Sparkles"), result.Rescanned);

        // Nothing DJ asks for the key: D reads the rest, and the plain mod still isn't offered.
        Directory.Delete(Dir("DJ Pickles"), true);
        var second = Deep(Input("Muzik", Mine), Cache());
        Assert.Contains(Dir("Glamour Sparkles"), second.Rescanned);
        Assert.Equal(DjSetupIssueKind.NothingFoundAskingForKey, Assert.Single(second.Issues).Kind);
    }

    [Fact]
    public void LooksLikeDjEffectsMod_TagsNameFolder_NotAdjust()
    {
        Assert.True(DjSetupCheck.LooksLikeDjEffectsMod(Vfx("Tagged", null, new[] { "vfx" })));
        Assert.True(DjSetupCheck.LooksLikeDjEffectsMod(Vfx("Base DJ Mod", null, null)));
        string named = Vfx("Plain Folder", null, null);
        PatchMeta(named, m => m["Name"] = "Pickles VFX Pack");
        Assert.True(DjSetupCheck.LooksLikeDjEffectsMod(named));
        Assert.False(DjSetupCheck.LooksLikeDjEffectsMod(Vfx("Adjust Djinn Hair", null, null)));
    }

    // [EDGE-dj-setup-check-8] [EDGE-dj-setup-check-41]
    [Fact]
    public void Deep_TwoDjMods_OneIssue_VersionOrDash()
    {
        Music("Muzik", Mine);
        Vfx("DJ Pickles V5", null, null, ("vfx/a.avfx", Fx(Loop)));
        Vfx("DJ Pickles V6", "6.586", null, ("vfx/a.avfx", Fx(Loop)));

        var issue = Assert.Single(Deep(Input("Muzik", Mine)).Issues);
        Assert.Equal(2, issue.Mods.Count);
        var v5 = issue.Mods.Single(m => m.Folder == "DJ Pickles V5");
        Assert.Equal(string.Empty, v5.Version);
        Assert.StartsWith("fx|DJ Pickles V5|-|", v5.DismissKey);
    }

    // [AC-dj-setup-check-9] [EDGE-dj-setup-check-9]
    [Fact]
    public void Deep_DismissedModHidden_NewOrNewVersionShown()
    {
        Music("Muzik", Mine);
        Vfx("DJ Old", "1.0", null, ("vfx/a.avfx", Fx(Loop)));
        var first = Assert.Single(Deep(Input("Muzik", Mine)).Issues);
        var dismissed = first.DismissKeys.ToHashSet();

        // Not offered again; only the "nothing asks for your path" notice is left.
        Assert.Equal(DjSetupIssueKind.NothingFoundAskingForKey, Assert.Single(Deep(Input("Muzik", Mine), dismissed: dismissed).Issues).Kind);

        Vfx("DJ New", "2.0", null, ("vfx/a.avfx", Fx(Loop)));
        Assert.Equal("DJ New", Assert.Single(Assert.Single(Deep(Input("Muzik", Mine), dismissed: dismissed).Issues).Mods).Folder);

        PatchMeta(Dir("DJ Old"), m => m["Version"] = "1.1");
        Assert.Contains("DJ Old", Assert.Single(Deep(Input("Muzik", Mine), dismissed: dismissed).Issues).Mods.Select(m => m.Folder));
    }

    // [AC-dj-setup-check-9]
    [Fact]
    public void Quick_DismissedNoSongs_ReArmedWhenSuggestionChanges()
    {
        EmptyMod("DJ VFX");
        Music("Muzik A", Loop, 2);
        var issue = Assert.Single(Quick(Input("DJ VFX", Loop)).Issues);
        var dismissed = issue.DismissKeys.ToHashSet();
        Assert.Empty(Quick(Input("DJ VFX", Loop), dismissed).Issues);

        Music("Muzik B", Loop, 9);
        Assert.Single(Quick(Input("DJ VFX", Loop), dismissed).Issues);
    }

    [Fact]
    public void DismissKeys_ChangeWithModKeySuggestion()
    {
        Music("Muzik", Loop);
        string a = Assert.Single(Assert.Single(Quick(Input("Muzik", Mine)).Issues).DismissKeys);
        string b = Assert.Single(Assert.Single(Quick(Input("Muzik", "sound/bpmother.scd")).Issues).DismissKeys);
        Assert.NotEqual(a, b);
        Assert.Equal($"key|{Dir("Muzik")}|{Mine}|{Loop}", a);
    }

    // [EDGE-dj-setup-check-10]
    [Fact]
    public void Deep_ExtraOldPaths_SetIncludedOnlyWhenPassed()
    {
        const string Old = "sound/bpmoldnam.scd"; // same length as Mine, so it fits
        Music("Muzik", Mine);
        Vfx("DJ Fx", null, null, ("vfx/a.avfx", Fx(Old)));

        Assert.DoesNotContain(Deep(Input("Muzik", Mine)).Issues, i => i.Kind == DjSetupIssueKind.EffectsAskForOtherPath);
        var issue = Assert.Single(Deep(Input("Muzik", Mine, extra: new[] { Old })).Issues);
        Assert.Contains(Old, issue.CandidatePaths);
        Assert.Equal(new[] { Old }, Assert.Single(issue.Mods).RequestedPaths);
    }

    // [AC-dj-setup-check-8]
    [Fact]
    public void Deep_NonStockKey_NothingFound_NoticeOnly()
    {
        Music("Muzik", Mine);
        var issue = Assert.Single(Deep(Input("Muzik", Mine)).Issues);
        Assert.Equal(DjSetupIssueKind.NothingFoundAskingForKey, issue.Kind);
        Assert.False(issue.HasFix);
        Assert.Equal($"noone|{Dir("Muzik")}|{Mine}", Assert.Single(issue.DismissKeys));
    }

    // [EDGE-dj-setup-check-40]
    [Fact]
    public void Deep_DanceModTmbNamesKey_NoNotice()
    {
        Music("Muzik", Mine);
        Vfx("Dances", null, null, ("chara/a.tmb", F.Tmb(("C063", Mine))));
        Assert.Empty(Deep(Input("Muzik", Mine, dance: "Dances")).Issues);

        F.WriteMod(Dir("Muzik"), new[] { ("chara/game/b.pap", "chara/b.pap", (byte[]?)F.Tmb(("C063", Mine))) },
            ("Songs", "A", new (string, string, byte[]?)[] { (Mine, "m.scd", new byte[] { 1 }) }));
        Assert.Empty(Deep(Input("Muzik", Mine)).Issues);
    }

    // [EDGE-dj-setup-check-45]
    [Fact]
    public void Classify_NeverGetsKey_TmbNamingOwnKeyNotAnimationFiles_StillCountsForD()
    {
        Music("Muzik", Mine);
        Vfx("DJ Fx", null, null, ("vfx/a.avfx", Fx(Loop)), ("chara/a.tmb", F.Tmb(("C063", Mine))));
        var issue = Assert.Single(Deep(Input("Muzik", Mine)).Issues);
        Assert.Equal(DjSetupIssueKind.EffectsAskForOtherPath, issue.Kind); // the own-key .tmb didn't block it

        // Without the .avfx to repoint, that .tmb alone is enough for D.
        File.Delete(Path.Combine(Dir("DJ Fx"), "vfx", "a.avfx"));
        Assert.Empty(Deep(Input("Muzik", Mine)).Issues);
    }

    // [EDGE-dj-setup-check-23]
    [Fact]
    public void Deep_CombinedModAsksForKey_NoIssue_NeverOffered()
    {
        F.WriteMod(Dir("Combined DJ"), new[] { ("vfx/game/a.avfx", "vfx/a.avfx", (byte[]?)Fx(Mine)) },
            ("Songs", "A", new (string, string, byte[]?)[] { (Mine, "m.scd", new byte[] { 1 }) }));
        Assert.Empty(Deep(Input("Combined DJ", Mine)).Issues);
    }

    // [EDGE-dj-setup-check-30]
    [Fact]
    public void EffectsFromDialogScan_OnlyWhenKeyAndModMatch_FiltersDjSelectableDismissed()
    {
        Music("Muzik", Mine);
        Vfx("DJ Fx", "3", null, ("vfx/a.avfx", Fx(Loop)));
        Vfx("Sparkles", null, null, ("vfx/a.avfx", Fx(Loop)));
        Vfx("DJ Blocked", null, null, ("vfx/a.avfx", Fx(Dam)));
        var found = SoundPathRepoint.FindRepointMods(_root, "Muzik", Mine, SoundPathRepoint.CandidatePaths(Stock, Mine));
        var input = Input("Muzik", Mine);

        var issue = Assert.Single(DjSetupCheck.EffectsFromDialogScan(input, new DjSetupDialogScan(Mine, Dir("Muzik"), found), None));
        Assert.Equal("DJ Fx", Assert.Single(issue.Mods).Folder);

        Assert.Empty(DjSetupCheck.EffectsFromDialogScan(input, new DjSetupDialogScan(Loop, Dir("Muzik"), found), None));
        Assert.Empty(DjSetupCheck.EffectsFromDialogScan(input, new DjSetupDialogScan(Mine, Dir("Other"), found), None));
        Assert.Empty(DjSetupCheck.EffectsFromDialogScan(input, new DjSetupDialogScan(Mine, Dir("Muzik"), found), issue.DismissKeys.ToHashSet()));
    }

    // [EDGE-dj-setup-check-1]
    [Fact]
    public void Evaluate_MissingRootModOrMeta_Empty()
    {
        Assert.Empty(Quick(new DjSetupInput("", "M", Loop, Stock, Array.Empty<string>(), "")).Issues);
        Assert.Empty(Quick(new DjSetupInput(_root + "-nope", "M", Loop, Stock, Array.Empty<string>(), "")).Issues);
        Assert.Empty(Quick(Input("", Loop)).Issues);
        Directory.CreateDirectory(Dir("NoMeta"));
        Assert.Empty(Deep(Input("NoMeta", Mine)).Issues);
    }

    // [EDGE-dj-setup-check-14]
    [Fact]
    public void Deep_UnreadableAvfxAndMeta_NoThrowNoPut()
    {
        Music("Muzik", Mine);
        string bad = Vfx("DJ Locked", null, null, ("vfx/a.avfx", Fx(Loop)));
        Vfx("DJ Good", null, null, ("vfx/a.avfx", Fx(Loop)));
        string corrupt = Vfx("DJ Corrupt Meta", null, null, ("vfx/a.avfx", Fx(Loop)));
        File.WriteAllText(Path.Combine(corrupt, "meta.json"), "{ nope");

        var cache = Cache();
        DjSetupResult result;
        using (File.Open(Path.Combine(bad, "vfx", "a.avfx"), FileMode.Open, FileAccess.Read, FileShare.None))
            result = Deep(Input("Muzik", Mine), cache);

        Assert.Equal(new[] { "DJ Good", "DJ Corrupt Meta" }.OrderBy(x => x),
            Assert.Single(result.Issues).Mods.Select(m => m.Folder).OrderBy(x => x));
        Assert.False(cache.TryGet(bad, out _));
        Assert.True(cache.TryGet(Dir("DJ Good"), out _));
    }

    // [EDGE-dj-setup-check-11] [EDGE-dj-setup-check-35]
    [Fact]
    public void StillCurrent_FalseOnRootModOrKeyChange()
    {
        var input = Input("Muzik", Mine);
        Assert.True(DjSetupCheck.StillCurrent(input, _root + "\\", " Muzik ", "Sound\\bpmsolona.scd"));
        Assert.False(DjSetupCheck.StillCurrent(input, _root + "x", "Muzik", Mine));
        Assert.False(DjSetupCheck.StillCurrent(input, _root, "Other", Mine));
        Assert.False(DjSetupCheck.StillCurrent(input, _root, "Muzik", Loop));
    }

    // [EDGE-dj-setup-check-38]
    [Fact]
    public void Recheck_FalseWhenModGainedSongsOrKeyNowUsed()
    {
        string vfx = EmptyMod("DJ VFX");
        Music("Muzik", Loop);
        var a = Assert.Single(Quick(Input("DJ VFX", Loop)).Issues);
        Assert.True(DjSetupCheck.Recheck(a, Input("DJ VFX", Loop)));
        Music("DJ VFX", Loop);
        Assert.False(DjSetupCheck.Recheck(a, Input("DJ VFX", Loop)));
        Assert.False(DjSetupCheck.Recheck(a, Input("Muzik", Loop)));

        var b = Assert.Single(Quick(Input("Muzik", Mine)).Issues);
        Assert.True(DjSetupCheck.Recheck(b, Input("Muzik", Mine)));
        Music("Muzik", Mine);
        Assert.False(DjSetupCheck.Recheck(b, Input("Muzik", Mine)));
        Assert.True(Directory.Exists(vfx));
    }

    // [AC-dj-setup-check-9] [EDGE-dj-setup-check-12]
    [Fact]
    public void ShouldRecord_OnlyNoAndAcknowledged()
    {
        Assert.True(DjSetupFlow.ShouldRecord(DjSetupAnswer.No));
        Assert.True(DjSetupFlow.ShouldRecord(DjSetupAnswer.Acknowledged));
        Assert.False(DjSetupFlow.ShouldRecord(DjSetupAnswer.Yes));
        Assert.False(DjSetupFlow.ShouldRecord(DjSetupAnswer.Unanswered));
        Assert.False(DjSetupFlow.ShouldRecord(DjSetupAnswer.Choose));
    }

    // [EDGE-dj-setup-check-22]
    [Fact]
    public void AddDismissed_DedupesCapsAt100KeepsNewest()
    {
        var existing = Enumerable.Range(0, 100).Select(i => "k" + i).ToList();
        var result = DjSetupCheck.AddDismissed(existing, new[] { "k5", "new", "", "  " });
        Assert.Equal(100, result.Count);
        Assert.Equal("new", result[^1]);
        Assert.Equal("k5", result[^2]);
        Assert.Single(result, k => k == "k5");
        Assert.DoesNotContain("k0", result);
    }

    // [AC-dj-setup-check-2] [EDGE-dj-setup-check-18] [EDGE-dj-setup-check-19]
    [Fact]
    public void ModHintFor_Cases()
    {
        string vfx = Vfx("DJ VFX", null, null, ("vfx/a.avfx", Fx(Loop)));
        string music = Music("Muzik", Loop);
        var suggested = MusicModScan.Inspect(music);

        var hint = DjSetupCheck.ModHintFor(vfx, _root, true, ModReadState.NoSongs, true, suggested)!;
        Assert.Equal(ModHintKind.NoSongsVfx, hint.Kind);
        Assert.Equal(music, hint.UseFolder);

        Assert.Equal(ModHintKind.NoSongs, DjSetupCheck.ModHintFor(vfx, _root, true, ModReadState.NoSongs, false, null)!.Kind);
        Assert.Null(DjSetupCheck.ModHintFor(music, _root, true, ModReadState.HasSongs, false, suggested));
        Assert.Null(DjSetupCheck.ModHintFor(vfx, _root, true, ModReadState.Unreadable, true, suggested));
        Assert.Null(DjSetupCheck.ModHintFor("", _root, false, null, false, suggested));

        var inside = DjSetupCheck.ModHintFor(Path.Combine(vfx, "vfx"), _root, false, null, false, suggested)!;
        Assert.Equal(ModHintKind.InsideMod, inside.Kind);
        Assert.Equal(vfx, inside.UseFolder);

        var root = DjSetupCheck.ModHintFor(_root, _root, false, null, false, suggested)!;
        Assert.Equal(ModHintKind.IsPenumbraRoot, root.Kind);
        Assert.Equal(music, root.UseFolder);

        Assert.Null(DjSetupCheck.ModHintFor(@"C:\Elsewhere", _root, false, null, false, suggested));
    }

    [Fact]
    public void EnclosingModFolder_Cases()
    {
        string mod = Vfx("DJ VFX", null, null, ("vfx/a.avfx", Fx(Loop)));
        Assert.Equal(mod, DjSetupCheck.EnclosingModFolder(Path.Combine(mod, "vfx", "game"), _root));
        Assert.Equal(mod, DjSetupCheck.EnclosingModFolder(mod + "\\", _root));
        Assert.Null(DjSetupCheck.EnclosingModFolder(_root, _root));
        Assert.Null(DjSetupCheck.EnclosingModFolder(Path.GetTempPath(), _root));
        Assert.Null(DjSetupCheck.EnclosingModFolder("", _root));
    }

    // ---- cache ---------------------------------------------------------------------------------

    // [AC-dj-setup-check-7] [EDGE-dj-setup-check-28]
    [Fact]
    public void Cache_UnchangedMods_NotRescanned()
    {
        Music("Muzik", Mine);
        Vfx("DJ A", "1", null, ("vfx/a.avfx", Fx(Loop)));
        Vfx("DJ B", "1", null, ("vfx/b.avfx", Fx(Loop)));

        var first = Deep(Input("Muzik", Mine), Cache());
        Assert.Equal(2, first.Rescanned.Count);

        var second = Deep(Input("Muzik", Mine), Cache()); // a fresh instance reads the file
        Assert.Empty(second.Rescanned);
        Assert.Equal(first.Issues.Single().DismissKeys, second.Issues.Single().DismissKeys);

        Touch(Path.Combine(Dir("DJ A"), "meta.json"));
        Assert.Equal(new[] { Dir("DJ A") }, Deep(Input("Muzik", Mine), Cache()).Rescanned);

        File.WriteAllBytes(Path.Combine(Dir("DJ B"), "vfx", "b.avfx"), Fx(Loop, Dam));
        Touch(Path.Combine(Dir("DJ B"), "vfx", "b.avfx"));
        Assert.Equal(new[] { Dir("DJ B") }, Deep(Input("Muzik", Mine), Cache()).Rescanned);

        Vfx("DJ C", null, null, ("vfx/c.avfx", Fx(Loop)));
        Assert.Equal(new[] { Dir("DJ C") }, Deep(Input("Muzik", Mine), Cache()).Rescanned);

        File.WriteAllText(_cacheFile, "garbage");
        Assert.Equal(3, Deep(Input("Muzik", Mine), Cache()).Rescanned.Count);
    }

    // [EDGE-dj-setup-check-28]
    [Fact]
    public void Cache_KeyChange_NoAvfxRescan_OnlyLazyTmbPapForNewPath()
    {
        const string Other = "sound/bpmothers.scd";
        Music("Muzik", Mine);
        Music("Muzik2", Other);
        Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        Deep(Input("Muzik", Mine), Cache());

        var cache = Cache();
        var result = Deep(Input("Muzik2", Other), cache);
        Assert.DoesNotContain(Dir("DJ A"), result.Rescanned);
        Assert.Single(result.Issues);
        Assert.True(cache.TryGet(Dir("DJ A"), out var entry));
        Assert.Contains(Loop, entry.TmbPapScanned);
    }

    // [EDGE-dj-setup-check-44]
    [Fact]
    public void Cache_ConfiguredModLibraryEdit_NoOtherRescan()
    {
        Music("Muzik", Mine);
        Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        Deep(Input("Muzik", Mine), Cache());

        Music("Muzik", Mine, songs: 4); // a playlist edit rewrites meta.json
        var result = Deep(Input("Muzik", Mine), Cache());
        Assert.Empty(result.Rescanned);
        Assert.Single(result.Issues);
    }

    // [EDGE-dj-setup-check-43]
    [Fact]
    public void Cache_PutAfterForgetFolder_DropsOnlyThatFolder_ForgetAllDropsBatch()
    {
        var cache = Cache();
        Directory.CreateDirectory(Dir("A"));
        Directory.CreateDirectory(Dir("B"));
        var a = new DjModEntry { Folder = Dir("A"), MetaStamp = "1" };
        var b = new DjModEntry { Folder = Dir("B"), MetaStamp = "1" };

        int start = cache.BeginScan();
        cache.Forget(Dir("A"));
        cache.Put(start, new[] { a, b });
        Assert.False(cache.TryGet(Dir("A"), out _));
        Assert.True(cache.TryGet(Dir("B"), out _));

        start = cache.BeginScan();
        cache.Forget();
        cache.Put(start, new[] { a, b });
        Assert.False(cache.TryGet(Dir("B"), out _));

        cache.Put(cache.BeginScan(), new[] { a });
        Assert.True(cache.TryGet(Dir("A"), out _));
    }

    // [EDGE-dj-setup-check-46] [EDGE-dj-setup-check-49]
    [Fact]
    public void Cache_ConcurrentPut_UniqueTemps_FailureLoggedNotThrown()
    {
        var one = Cache();
        var two = Cache();
        var dirs = Enumerable.Range(0, 20).Select(i => Directory.CreateDirectory(Dir("M" + i)).FullName).ToList();
        Parallel.ForEach(dirs, d => (d.EndsWith('0') ? one : two).Put(0, new[] { new DjModEntry { Folder = d, MetaStamp = "1" } }));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(_cacheFile)!, "*.tmp"));
        Assert.NotNull(Newtonsoft.Json.JsonConvert.DeserializeObject<List<DjModEntry>>(File.ReadAllText(_cacheFile)));

        // Unwritable: a folder where the file should be.
        string blocked = Path.Combine(_root + "-cache", "blocked.json");
        Directory.CreateDirectory(blocked);
        var bad = new DjSetupScanCache(blocked);
        bad.Put(0, new[] { new DjModEntry { Folder = dirs[0], MetaStamp = "1" } });
        bad.Forget();

        Music("Muzik", Mine);
        Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        Assert.Single(Deep(Input("Muzik", Mine), bad).Issues);
    }

    // [EDGE-dj-setup-check-47]
    [Fact]
    public void Cache_StampTakenBeforeRead_ChangedDuringReadRescanned()
    {
        string a = Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        string file = Path.Combine(a, "vfx", "a.avfx");
        var found = SoundPathRename.ScanRequestedScd(a, CancellationToken.None, f =>
        {
            if (f == file) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(1)); // changed between stamp and read
        });
        var hit = found[Path.Combine("vfx", "a.avfx")];
        Assert.NotEqual(File.GetLastWriteTimeUtc(file).Ticks, hit.Ticks);
    }

    // [EDGE-dj-setup-check-48]
    [Fact]
    public void Cache_DeletedFolderPruned()
    {
        Music("Muzik", Mine);
        Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        Vfx("DJ B", null, null, ("vfx/b.avfx", Fx(Loop)));
        Deep(Input("Muzik", Mine), Cache());

        Directory.Delete(Dir("DJ B"), true);
        Touch(Path.Combine(Dir("DJ A"), "meta.json"));
        var result = Deep(Input("Muzik", Mine), Cache());
        Assert.DoesNotContain(result.Issues.SelectMany(i => i.Mods), m => m.Folder == "DJ B");
        Assert.DoesNotContain("DJ B", File.ReadAllText(_cacheFile));
    }

    // [EDGE-dj-setup-check-29]
    [Fact]
    public void Deep_CancelledMidScan_FinishedModsKept_HalfReadModNotPut()
    {
        Music("Muzik", Mine);
        Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        Vfx("DJ B", null, null, ("vfx/b1.avfx", Fx(Loop)), ("vfx/b2.avfx", Fx(Loop)));
        Vfx("DJ C", null, null, ("vfx/c.avfx", Fx(Loop)));
        using var cts = new CancellationTokenSource();
        var read = new List<string>();

        Assert.ThrowsAny<OperationCanceledException>(() => DjSetupCheck.Evaluate(Input("Muzik", Mine), None, DjSetupScope.Deep, Cache(), cts.Token,
            f => { read.Add(Path.GetFileName(f)); if (Path.GetFileName(f) == "b1.avfx") cts.Cancel(); }));

        Assert.Equal(new[] { "a.avfx", "b1.avfx" }, read); // stopped within one file
        var cache = Cache();
        Assert.True(cache.TryGet(Dir("DJ A"), out var a) && a.Scanned);
        Assert.False(cache.TryGet(Dir("DJ B"), out _));
        Assert.False(cache.TryGet(Dir("DJ C"), out _));
    }

    // [EDGE-dj-setup-check-29]
    [Fact]
    public void Deep_CancelledBeforeStart_NothingPut()
    {
        Music("Muzik", Mine);
        Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            DjSetupCheck.Evaluate(Input("Muzik", Mine), None, DjSetupScope.Deep, Cache(), cts.Token));
        Assert.False(Cache().TryGet(Dir("DJ A"), out _));
    }

    // [EDGE-dj-setup-check-14]
    [Fact]
    public void Deep_ConfiguredModUnreadable_NoNotice_EffectsStillOffered()
    {
        string muzik = F.WriteMod(Dir("Muzik"), new[] { ("vfx/game/m.avfx", "vfx/m.avfx", (byte[]?)Fx(Lolo)) },
            ("Songs", "A", new (string, string, byte[]?)[] { (Mine, "m.scd", new byte[] { 1 }) }));
        Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        using (File.Open(Path.Combine(muzik, "vfx", "m.avfx"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var issue = Assert.Single(Deep(Input("Muzik", Mine)).Issues);
            Assert.Equal(DjSetupIssueKind.EffectsAskForOtherPath, issue.Kind);
        }
        Directory.Delete(Dir("DJ A"), true);
        using (File.Open(Path.Combine(muzik, "vfx", "m.avfx"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Empty(Deep(Input("Muzik", Mine)).Issues); // unknown counts as asked: no D
    }

    [Fact]
    public void Cache_ForgetMany_OneGeneration_OthersKept()
    {
        var cache = Cache();
        foreach (string n in new[] { "A", "B", "C" }) Directory.CreateDirectory(Dir(n));
        cache.Put(0, new[] { "A", "B", "C" }.Select(n => new DjModEntry { Folder = Dir(n), MetaStamp = "1" }));
        int start = cache.BeginScan();
        cache.Forget(new[] { Dir("A"), Dir("B") });
        Assert.False(cache.TryGet(Dir("A"), out _));
        Assert.True(cache.TryGet(Dir("C"), out _));
        cache.Put(start, new[] { new DjModEntry { Folder = Dir("B"), MetaStamp = "1" } });
        Assert.False(cache.TryGet(Dir("B"), out _));
    }

    // ---- QA follow-ups -------------------------------------------------------------------------

    // [EDGE-dj-setup-check-28]
    [Fact]
    public void Cache_DjModNewOrChangedEffectOrAnimationFile_Rescanned()
    {
        Music("Muzik", Mine);
        string a = Vfx("DJ A", null, null, ("vfx/quiet.avfx", Fx()), ("vfx/b.avfx", Fx(Mine)));
        Assert.Empty(Deep(Input("Muzik", Mine), Cache()).Issues);

        File.WriteAllBytes(Path.Combine(a, "vfx", "quiet.avfx"), Fx(Loop)); // a file that asked for nothing now asks
        Touch(Path.Combine(a, "vfx", "quiet.avfx"));
        var after = Deep(Input("Muzik", Mine), Cache());
        Assert.Contains(Dir("DJ A"), after.Rescanned);

        File.WriteAllBytes(Path.Combine(a, "vfx", "new.avfx"), Fx(Loop)); // a new file
        Assert.Contains(Dir("DJ A"), Deep(Input("Muzik", Mine), Cache()).Rescanned);
    }

    // [EDGE-dj-setup-check-28]
    [Fact]
    public void Cache_DeletedBlockingPap_ReOffered()
    {
        Music("Muzik", Mine);
        string a = Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)), ("chara/x.pap", F.Tmb(("C063", Loop))));
        Assert.DoesNotContain(Deep(Input("Muzik", Mine), Cache()).Issues, i => i.Kind == DjSetupIssueKind.EffectsAskForOtherPath);

        File.Delete(Path.Combine(a, "chara", "x.pap"));
        var issue = Assert.Single(Deep(Input("Muzik", Mine), Cache()).Issues);
        Assert.Equal(DjSetupIssueKind.EffectsAskForOtherPath, issue.Kind);
    }

    // [EDGE-dj-setup-check-27] [EDGE-dj-setup-check-28]
    [Fact]
    public void Cache_V3DefaultModEdit_Rescanned()
    {
        Music("Muzik", Mine);
        string v3 = Path.Combine(_root, "DJ V3");
        Directory.CreateDirectory(Path.Combine(v3, "vfx"));
        File.WriteAllBytes(Path.Combine(v3, "vfx", "a.avfx"), Fx(Loop));
        File.WriteAllText(Path.Combine(v3, "meta.json"), "{\"FileVersion\":3,\"Name\":\"DJ V3\"}");
        File.WriteAllText(Path.Combine(v3, "default_mod.json"), "{\"Files\":{\"" + Loop + "\":\"m.scd\"}}");
        Assert.DoesNotContain(Deep(Input("Muzik", Mine), Cache()).Issues, i => i.Kind == DjSetupIssueKind.EffectsAskForOtherPath);

        File.WriteAllText(Path.Combine(v3, "default_mod.json"), "{\"Files\":{}}");
        Touch(Path.Combine(v3, "default_mod.json"));
        Assert.Equal(DjSetupIssueKind.EffectsAskForOtherPath, Assert.Single(Deep(Input("Muzik", Mine), Cache()).Issues).Kind);
    }

    // [AC-dj-setup-check-8] [AC-dj-setup-check-9]
    [Fact]
    public void Deep_RepointDismissed_NothingFoundStillWarns()
    {
        Music("Muzik", Mine);
        Vfx("DJ A", "1", null, ("vfx/a.avfx", Fx(Loop)));
        var c = Assert.Single(Deep(Input("Muzik", Mine)).Issues);
        var d = Assert.Single(Deep(Input("Muzik", Mine), dismissed: c.DismissKeys.ToHashSet()).Issues);
        Assert.Equal(DjSetupIssueKind.NothingFoundAskingForKey, d.Kind);
    }

    // [EDGE-dj-setup-check-14]
    [Fact]
    public void Deep_UnreadableDjMod_NoFalseNothingFound()
    {
        Music("Muzik", Mine);
        string a = Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Mine)), ("vfx/b.avfx", Fx(Mine)));
        using (File.Open(Path.Combine(a, "vfx", "b.avfx"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Empty(Deep(Input("Muzik", Mine)).Issues);
        Assert.Empty(Deep(Input("Muzik", Mine)).Issues);
    }

    // [EDGE-dj-setup-check-22] [EDGE-dj-setup-check-28]
    [Fact]
    public void Cache_DamagedEntry_DroppedAndRescanned()
    {
        Music("Muzik", Mine);
        Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        Deep(Input("Muzik", Mine), Cache());
        var list = JArray.Parse(File.ReadAllText(_cacheFile));
        list[0]["RequestedScd"] = null;
        list[0]["HitStamps"] = new JArray(JValue.CreateNull());
        File.WriteAllText(_cacheFile, list.ToString());

        var result = Deep(Input("Muzik", Mine), Cache());
        Assert.Contains(Dir("DJ A"), result.Rescanned);
        Assert.Single(result.Issues);
    }

    [Fact]
    public void Cache_TrailingSpaceFolder_KeptAsIs()
    {
        string dir = @"\\?\" + Path.Combine(_root, "DJ space ");
        Directory.CreateDirectory(dir);
        var cache = Cache();
        cache.Put(0, new[] { new DjModEntry { Folder = dir, MetaStamp = "1" } });
        Assert.True(cache.TryGet(dir, out _));
        Directory.Delete(dir);
    }

    // [EDGE-dj-setup-check-41]
    [Fact]
    public void Meta_NonTextNameOrVersion_FolderNameAndNoVersion()
    {
        Music("Muzik", Mine);
        string a = Vfx("DJ Odd", null, null, ("vfx/a.avfx", Fx(Loop)));
        PatchMeta(a, m => { m["Name"] = new JObject { ["x"] = "y" }; m["Version"] = new JArray(1, 2); });
        var mod = Assert.Single(Assert.Single(Deep(Input("Muzik", Mine)).Issues).Mods);
        Assert.Equal("DJ Odd", mod.DisplayName);
        Assert.Equal(string.Empty, mod.Version);
        Assert.DoesNotContain("\n", mod.DismissKey);

        string b = Vfx("Plain", null, null);
        PatchMeta(b, m => m["Name"] = new JObject { ["n"] = "DJ" });
        Assert.False(DjSetupCheck.LooksLikeDjEffectsMod(b));
    }

    // [EDGE-dj-setup-check-29]
    [Fact]
    public void DjSetupRuns_ThrowingCancelCallback_OthersStillCancelled()
    {
        var runs = new DjSetupRuns();
        var (_, t1) = runs.Start(false, CancellationToken.None);
        var (_, t2) = runs.Start(false, CancellationToken.None);
        t1.Register(() => throw new InvalidOperationException("boom"));
        var (_, t3) = runs.Start(true, CancellationToken.None);
        Assert.True(t1.IsCancellationRequested && t2.IsCancellationRequested);
        Assert.False(t3.IsCancellationRequested);
    }

    // ---- repoint fix ---------------------------------------------------------------------------

    private SoundPathRenameResult ApplyFix(DjSetupIssue issue, Action<AvfxHit, byte[]>? observe = null)
    {
        var plan = SoundPathRepoint.BuildRepointPlan(_root, "Muzik", issue.Target, issue.CandidatePaths, issue.Mods.Select(m => m.Folder).ToList());
        Assert.True(plan.CanApply, string.Join("\n", plan.Errors));
        return SoundPathRepoint.ApplyRepoint(plan, _ => PenumbraApi.ApiResult.Success, _backup, observe);
    }

    // [AC-dj-setup-check-6] [EDGE-dj-setup-check-26]
    [Fact]
    public void RepointFix_EndToEnd_IssueClearedWithoutForget()
    {
        Music("Muzik", Mine);
        Vfx("DJ A", "1", null, ("vfx/a.avfx", Fx(Loop)));
        var issue = Assert.Single(Deep(Input("Muzik", Mine), Cache()).Issues);

        Assert.True(ApplyFix(issue).Succeeded);

        // The patched .avfx no longer matches its stamp, so it is rescanned and now asks for the key.
        var after = Deep(Input("Muzik", Mine), Cache());
        Assert.Contains(Dir("DJ A"), after.Rescanned);
        Assert.Empty(after.Issues);
    }

    // [EDGE-dj-setup-check-15] [EDGE-dj-setup-check-38]
    [Fact]
    public void RepointFix_StalePlan_ErrorsNothingWritten_EntryForgotten()
    {
        Music("Muzik", Mine);
        string a = Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        var cache = Cache();
        var issue = Assert.Single(Deep(Input("Muzik", Mine), cache).Issues);

        string file = Path.Combine(a, "vfx", "a.avfx");
        File.WriteAllBytes(file, Fx("sound/zz/other.scd"));
        byte[] before = File.ReadAllBytes(file);
        var plan = SoundPathRepoint.BuildRepointPlan(_root, "Muzik", issue.Target, issue.CandidatePaths, new[] { "DJ A" });
        Assert.False(plan.CanApply);
        Assert.False(SoundPathRepoint.ApplyRepoint(plan, _ => PenumbraApi.ApiResult.Success, _backup).Succeeded);
        Assert.Equal(before, File.ReadAllBytes(file));

        cache.Forget(a);
        Assert.False(cache.TryGet(a, out _));
    }

    // [EDGE-dj-setup-check-16]
    [Fact]
    public void RepointFix_WriteFails_Restored()
    {
        Music("Muzik", Mine);
        string a = Vfx("DJ A", null, null, ("vfx/a.avfx", Fx(Loop)));
        string b = Vfx("DJ B", null, null, ("vfx/b.avfx", Fx(Loop)));
        var issue = Assert.Single(Deep(Input("Muzik", Mine)).Issues);
        string fa = Path.Combine(a, "vfx", "a.avfx"), fb = Path.Combine(b, "vfx", "b.avfx");
        byte[] aOriginal = File.ReadAllBytes(fa);
        File.SetAttributes(fb, FileAttributes.ReadOnly);

        var result = ApplyFix(issue);

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrEmpty(result.BackupFolder));
        Assert.Equal(aOriginal, File.ReadAllBytes(fa));
    }

    // [AC-dj-setup-check-6]
    [Fact]
    public void Classify_MatchesScanModClassification()
    {
        Music("Muzik", Mine);
        F.WriteMod(Dir("Owns"), new[] { ("vfx/game/a.avfx", "vfx/a.avfx", (byte[]?)Fx(Loop)) },
            ("Songs", "A", new (string, string, byte[]?)[] { (Loop, "m.scd", new byte[] { 1 }) }));
        Vfx("Anim", null, null, ("vfx/a.avfx", Fx(Loop)), ("chara/x.tmb", F.Tmb(("C063", Loop))));
        Vfx("Short", null, null, ("vfx/a.avfx", Fx(Dam)));
        Vfx("Fine", null, null, ("vfx/a.avfx", Fx(Loop)));

        var found = SoundPathRepoint.FindRepointMods(_root, "Muzik", Mine, SoundPathRepoint.CandidatePaths(Stock, Mine));
        foreach (var m in found)
            Assert.Equal(m.Block, SoundPathRepoint.Classify(m.ScdKeys.Count, m.BlockingFiles.Count, m.RequestedPaths, Mine));
        Assert.Equal(4, found.Count);
    }

    [Fact]
    public void ScanRequestedScd_MatchesScanForAvfxHits()
    {
        string a = Vfx("Fx", null, null, ("vfx/a.avfx", Fx(Loop, Dam)), ("vfx/b.avfx", Fx()), ("vfx/c.avfx", Fx(Mine)));
        var found = SoundPathRename.ScanRequestedScd(a, CancellationToken.None);
        Assert.Equal(2, found.Count);
        Assert.Equal(new[] { Loop, Dam }, found[Path.Combine("vfx", "a.avfx")].Paths.OrderBy(p => p, StringComparer.Ordinal));
        Assert.Equal(SoundPathRename.CountAvfxReferences(a, Loop) > 0, found.Values.Any(v => v.Paths.Contains(Loop)));
    }

    [Fact]
    public void ScanForBlockersMultiPath_MatchesSinglePath()
    {
        string a = Vfx("Fx", null, null, ("chara/x.tmb", F.Tmb(("C063", Loop))), ("chara/y.pap", F.Tmb(("C063", Dam))));
        var multi = SoundPathRename.ScanForBlockers(a, new[] { Loop, Dam, Lolo }, CancellationToken.None);
        foreach (string p in new[] { Loop, Dam, Lolo })
            Assert.Equal(SoundPathRename.ScanForBlockers(a, p).OrderBy(x => x), multi[p].OrderBy(x => x));
        Assert.Single(multi[Loop]);
        Assert.Empty(multi[Lolo]);
    }

    // ---- flow ----------------------------------------------------------------------------------

    private sealed class FakeHost : IDjSetupHost
    {
        public readonly HashSet<string> Dismissed = new();
        public readonly List<string> Log = new();
        public Func<DjSetupIssue, CancellationToken, Task<DjSetupAnswer>> Answer = (_, _) => Task.FromResult(DjSetupAnswer.No);
        public Func<DjSetupInput, IReadOnlyList<DjSetupIssue>> Next = _ => Array.Empty<DjSetupIssue>();
        public Func<DjSetupIssue, DjChooseResult> Chosen = _ => new DjChooseResult(false, Array.Empty<string>(), Array.Empty<string>());
        public bool Current = true, Holds = true;
        public Task PromptGate = Task.CompletedTask, ApplyGate = Task.CompletedTask;
        public DjSetupInput? LastSnapshot;

        public IReadOnlySet<string> ReadDismissed() { Log.Add("read"); return Dismissed.ToHashSet(); }
        public void RecordDismissed(IEnumerable<string> keys) { foreach (var k in keys) Dismissed.Add(k); Log.Add("record"); }
        public DjSetupInput Snapshot(IReadOnlyCollection<string> extra) =>
            LastSnapshot = new DjSetupInput("r", "m", Mine, Stock, extra.ToList(), "");
        public bool StillCurrent(DjSetupInput input) { Log.Add("current"); return Current; }
        public bool Recheck(DjSetupIssue issue, DjSetupInput input) { Log.Add("recheck"); return Holds; }
        public async Task WaitPromptGateAsync(CancellationToken ct) { Log.Add("promptgate"); await PromptGate.WaitAsync(ct); }
        public async Task WaitApplyGateAsync(CancellationToken ct) { Log.Add("applygate"); await ApplyGate.WaitAsync(ct); }
        public Task<DjSetupAnswer> ShowAsync(DjSetupIssue issue, CancellationToken ct) { Log.Add("show:" + issue.DismissKeys[0]); return Answer(issue, ct); }
        public Task<bool> ApplyAsync(DjSetupIssue issue, CancellationToken ct) { Log.Add("apply:" + issue.DismissKeys[0]); return Task.FromResult(true); }
        public Task<DjChooseResult> ChooseAsync(DjSetupIssue issue, CancellationToken ct) { Log.Add("choose"); return Task.FromResult(Chosen(issue)); }
        public Task<IReadOnlyList<DjSetupIssue>> ReevaluateAsync(DjSetupInput input, CancellationToken ct) { Log.Add("reeval"); return Task.FromResult(Next(input)); }
    }

    private static DjSetupIssue Issue(string key, DjSetupIssueKind kind = DjSetupIssueKind.KeyNotUsedBySongs) =>
        new() { Kind = kind, DismissKeys = new[] { key }, HasFix = true };

    private static DjSetupIssue Effects(params string[] folders) =>
        new DjSetupIssue { Kind = DjSetupIssueKind.EffectsAskForOtherPath, Target = Mine, CandidatePaths = Stock }
            .WithMods(folders.Select(f => new DjEffectsMod(f, f, "", new[] { Loop }, "fx|" + f)).ToList());

    private static DjSetupInput FlowInput(params string[] extra) => new("r", "m", Mine, Stock, extra, "");

    // [AC-dj-setup-check-9] [EDGE-dj-setup-check-12] [EDGE-dj-setup-check-37]
    [Fact]
    public async Task Flow_NoRecordsAndContinues_UnansweredStops_AcknowledgedRecords()
    {
        var host = new FakeHost();
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a"), Issue("b") }, host, CancellationToken.None);
        Assert.Equal(new[] { "a", "b" }, host.Dismissed.OrderBy(x => x));

        host = new FakeHost { Answer = (_, _) => Task.FromResult(DjSetupAnswer.Unanswered) };
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a"), Issue("b") }, host, CancellationToken.None);
        Assert.Empty(host.Dismissed);
        Assert.Single(host.Log, l => l.StartsWith("show:"));

        host = new FakeHost { Answer = (_, _) => Task.FromResult(DjSetupAnswer.Acknowledged) };
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("d", DjSetupIssueKind.NothingFoundAskingForKey) }, host, CancellationToken.None);
        Assert.Contains("d", host.Dismissed);
    }

    // [EDGE-dj-setup-check-26]
    [Fact]
    public async Task Flow_AtMostThreeRounds()
    {
        int n = 0;
        var host = new FakeHost
        {
            Answer = (_, _) => Task.FromResult(DjSetupAnswer.Yes),
            Next = _ => new[] { Issue("next" + ++n) },
        };
        var outcome = await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("first") }, host, CancellationToken.None);
        Assert.Equal(3, host.Log.Count(l => l.StartsWith("apply:")));
        Assert.Equal(2, host.Log.Count(l => l == "reeval"));
        Assert.True(outcome.Changed);
    }

    // [EDGE-dj-setup-check-11] [EDGE-dj-setup-check-38]
    [Fact]
    public async Task Flow_RereadsDismissedStillCurrentRecheck_BeforeEachShowAndBeforeApply()
    {
        var host = new FakeHost { Answer = (_, _) => Task.FromResult(DjSetupAnswer.Yes) };
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host, CancellationToken.None);
        int show = host.Log.IndexOf("show:a"), apply = host.Log.IndexOf("apply:a");
        Assert.True(host.Log.IndexOf("read") < show && host.Log.IndexOf("current") < show && host.Log.IndexOf("recheck") < show);
        Assert.True(host.Log.LastIndexOf("current") > show && host.Log.LastIndexOf("recheck") > show && host.Log.LastIndexOf("recheck") < apply);

        host = new FakeHost { Current = false };
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host, CancellationToken.None);
        Assert.DoesNotContain(host.Log, l => l.StartsWith("show:"));

        host = new FakeHost();
        host.Answer = (_, _) => { host.Holds = false; return Task.FromResult(DjSetupAnswer.Yes); };
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host, CancellationToken.None);
        Assert.DoesNotContain(host.Log, l => l.StartsWith("apply:"));
        Assert.Contains("reeval", host.Log);

        host = new FakeHost();
        host.Dismissed.Add("a");
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host, CancellationToken.None);
        Assert.DoesNotContain(host.Log, l => l.StartsWith("show:"));
    }

    // [EDGE-dj-setup-check-17] [EDGE-dj-setup-check-34]
    [Fact]
    public async Task Flow_WaitsPromptGateBeforeShow_ApplyGateBeforeApply_CancelEndsWait()
    {
        var prompt = new TaskCompletionSource();
        var apply = new TaskCompletionSource();
        var host = new FakeHost { PromptGate = prompt.Task, ApplyGate = apply.Task, Answer = (_, _) => Task.FromResult(DjSetupAnswer.Yes) };
        var run = DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host, CancellationToken.None);
        await Task.Delay(50);
        Assert.DoesNotContain(host.Log, l => l.StartsWith("show:"));
        prompt.SetResult();
        await Task.Delay(50);
        Assert.Contains("show:a", host.Log);
        Assert.DoesNotContain(host.Log, l => l.StartsWith("apply:"));
        apply.SetResult();
        await run;
        Assert.Contains("apply:a", host.Log);

        using var cts = new CancellationTokenSource();
        host = new FakeHost { PromptGate = new TaskCompletionSource().Task };
        run = DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host, cts.Token);
        cts.Cancel();
        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(outcome.Changed);
        Assert.DoesNotContain(host.Log, l => l.StartsWith("show:"));
    }

    // [AC-dj-setup-check-10] [EDGE-dj-setup-check-29] [EDGE-dj-setup-check-52]
    [Fact]
    public async Task Flow_TwoRunsSameIssue_OnePrompt()
    {
        var runs = new DjSetupRuns();
        var showing = new TaskCompletionSource();
        var (seq1, ct1) = runs.Start(userTriggered: false, CancellationToken.None);
        var host1 = new FakeHost
        {
            Answer = async (_, ct) =>
            {
                showing.SetResult();
                try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
                return DjSetupAnswer.Unanswered; // the prompt was hidden
            },
        };
        var run1 = DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host1, ct1);
        await showing.Task;

        var (seq2, ct2) = runs.Start(userTriggered: true, CancellationToken.None);
        Assert.True(ct1.IsCancellationRequested);
        await run1;
        Assert.Empty(host1.Dismissed);

        var host2 = new FakeHost();
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host2, ct2);
        Assert.Single(host2.Log, l => l == "show:a");
        runs.End(seq1);
        runs.End(seq2);

        // A No in one run is seen by the next through the re-read.
        var host3 = new FakeHost();
        host3.Dismissed.UnionWith(host2.Dismissed);
        await DjSetupFlow.RunAsync(FlowInput(), new[] { Issue("a") }, host3, CancellationToken.None);
        Assert.DoesNotContain(host3.Log, l => l.StartsWith("show:"));
    }

    // [EDGE-dj-setup-check-29]
    [Fact]
    public void DjSetupRuns_UserStartCancelsAllOlder_StartupCancelsNone()
    {
        var runs = new DjSetupRuns();
        var (_, a) = runs.Start(false, CancellationToken.None);
        var (_, b) = runs.Start(false, CancellationToken.None);
        Assert.False(a.IsCancellationRequested);
        var (_, c) = runs.Start(true, CancellationToken.None);
        Assert.True(a.IsCancellationRequested && b.IsCancellationRequested);
        Assert.False(c.IsCancellationRequested);

        using var closing = new CancellationTokenSource();
        var (_, d) = runs.Start(false, closing.Token);
        closing.Cancel();
        Assert.True(d.IsCancellationRequested);
    }

    // [EDGE-dj-setup-check-29] [EDGE-dj-setup-check-52]
    [Fact]
    public void DjSetupRuns_OlderRunEndingInlineWhileCancelled_NoThrow()
    {
        var runs = new DjSetupRuns();
        var (s1, t1) = runs.Start(false, CancellationToken.None);
        var (s2, t2) = runs.Start(false, CancellationToken.None);
        t1.Register(() => runs.End(s1)); // finishes on the cancelling thread, as a UI continuation would
        t2.Register(() => runs.End(s2));

        var (s3, t3) = runs.Start(true, CancellationToken.None);

        Assert.True(t1.IsCancellationRequested && t2.IsCancellationRequested);
        Assert.False(t3.IsCancellationRequested);
        runs.End(s3);
        runs.Start(true, CancellationToken.None); // nothing left to cancel; no throw
    }

    // [AC-dj-setup-check-12] [EDGE-dj-setup-check-36] [EDGE-dj-setup-check-54]
    [Fact]
    public async Task Flow_Choose_DismissOnlyIfApplied_ElseUnanswered_CollectsRenamedFrom()
    {
        var host = new FakeHost { Answer = (_, _) => Task.FromResult(DjSetupAnswer.Choose) };
        var outcome = await DjSetupFlow.RunAsync(FlowInput(), new[] { Effects("A", "B") }, host, CancellationToken.None);
        Assert.Empty(host.Dismissed);
        Assert.DoesNotContain("reeval", host.Log);
        Assert.False(outcome.Changed);

        host = new FakeHost
        {
            Answer = (_, _) => Task.FromResult(DjSetupAnswer.Choose),
            Chosen = _ => new DjChooseResult(true, new[] { "A" }, new[] { "sound/bpmold.scd" }),
        };
        outcome = await DjSetupFlow.RunAsync(FlowInput(), new[] { Effects("A", "B") }, host, CancellationToken.None);
        Assert.Equal(new[] { "fx|B" }, host.Dismissed);
        Assert.Contains("reeval", host.Log);
        Assert.Contains("sound/bpmold.scd", outcome.RenamedFrom);
        Assert.Contains("sound/bpmold.scd", host.LastSnapshot!.ExtraOldPaths);
    }
}
