using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pickles_Playlist_Editor.Tools;
using Xunit;

namespace ScdAudioTests;

/// <summary>Look up artists: the UI flow, packaging, strings and the key, read from source.</summary>
public sealed class ArtistLookupWiringTests
{
    private const string FpcalcExeSha = "1fff0e00387ae96eb461f9913511e3adfd4f634cf80c67c761fc88f69027251e";
    private const string FpcalcZipSha = "b74369726676670af3ab0eadff45f960cf969fdf4a87a971ba37eaf8d530e874";

    private static string Root => RuntimeTargetTests.RepoRoot();

    private static string Src(string rel) => File.ReadAllText(Path.Combine(Root, rel));

    private static string Method(string src, string signature)
    {
        int start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        int open = src.IndexOf('{', start), depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        return src[start..];
    }

    private static void InOrder(string s, params string[] parts)
    {
        int at = -1;
        foreach (var p in parts)
        {
            int i = s.IndexOf(p, at + 1, StringComparison.Ordinal);
            Assert.True(i > at, $"'{p}' missing or out of order");
            at = i;
        }
    }

    private static string Lookup => Src("ui/MainWindow.ArtistLookup.cs");
    private static string Click => Method(Lookup, "private async void LookUpArtistsMenuItem_Click(") + Method(Lookup, "private async Task LookUpArtistsAsync(");
    private static string Flow => Method(Lookup, "private async Task RunArtistLookupAsync(");

    [Fact] // [AC-artist-lookup-1] [EDGE-artist-lookup-3] [EDGE-artist-lookup-32]
    public void Wiring_LookupMenuAndGuards()
    {
        string menu = Src("ui/MainWindow.ContextMenu.cs");
        foreach (var builder in new[] { "BuildContextMenu(", "BuildRootContextMenu(" })
            Assert.Contains("UpdateMetadataMenuItem_Click", Method(menu, builder));
        // Update Metadata runs the lookup after the tag renames.
        InOrder(Method(Src("ui/MainWindow.UpdateMetadata.cs"), "private async void UpdateMetadataMenuItem_Click("),
            "RenameFromTagsAsync(targets, quiet: true)", "LookUpArtistsAsync(targets, quiet: true)");

        Assert.Contains("!t.playlist.IsVFXGroup()", Click);
        Assert.Contains("if (_tagRenameRunning || _backfillRunning || _artistLookupRunning)", Click);
        InOrder(Click, "_artistLookupRunning = true;", "RunArtistLookupAsync(", "finally", "HideBusyCancel();", "ClearProgressDisplay();", "_artistLookupRunning = false;");
        Assert.Contains("if (_artistLookupRunning) { await ShowDialogAsync(", Src("ui/MainWindow.TagRename.cs"));
        Assert.Contains("if (_artistLookupRunning) { await ShowDialogAsync(", Src("ui/MainWindow.Backfill.cs"));
    }

    [Fact] // [AC-artist-lookup-9] [EDGE-artist-lookup-16] [EDGE-artist-lookup-17]
    public void Wiring_NoKeyNoFpcalcMessages()
    {
        InOrder(Click, "AcoustIdKey.Value is not { } key", "ArtistLookup_NoKey", "!Fpcalc.Available", "ArtistLookup_NoFpcalc", "RunArtistLookupAsync(");
        Assert.DoesNotContain("ArtistLookupPlan.Select(", Click);
    }

    [Fact] // [AC-artist-lookup-2] [EDGE-artist-lookup-18]
    public void Wiring_ConsentAfterSelectBeforeAudio()
    {
        InOrder(Flow, "ResolveTagsForRename(entries, modRoot, gens, ", "ArtistLookupPlan.Select(", "ArtistLookupText.NothingToLookUp(",
            "Settings.ArtistLookupConsented", "ArtistLookup_Consent", "Settings.ArtistLookupConsented = true", "ArtistLookupRun.RunAsync(");
        string consent = Flow[Flow.IndexOf("if (!Settings.ArtistLookupConsented)", StringComparison.Ordinal)..Flow.IndexOf("Settings.ArtistLookupConsented = true", StringComparison.Ordinal)];
        Assert.Contains("if (answer != ContentDialogResult.Primary || ct.IsCancellationRequested) return;", consent);
        Assert.DoesNotContain("Fpcalc", Method(Src("ui/MainWindow.TagRename.cs"), "ResolveTagsForRename("));
        Assert.Contains("\"ArtistLookupConsented\"", Src("Settings.cs"));
        string text = NameFromTagsTests.En("ArtistLookup_Consent");
        Assert.Contains("fingerprint", text);
        Assert.Contains("AcoustID", text);
    }

    [Fact] // [AC-artist-lookup-3]
    public void Wiring_OffUiThreadWithCancel()
    {
        Assert.Contains("CreateLinkedTokenSource(_closingCts.Token)", Flow);
        InOrder(Flow, "ShowBusyCancel(", "Prog_ArtistLookup", "await Task.Run(() => ArtistLookupRun.RunAsync(paths, deps, progress, ct))");
        Assert.Contains("LibraryReadGate.Shared.Enter(", Flow);
        Assert.Contains("await Task.Run(() => ResolveTagsForRename(", Flow);
    }

    [Fact] // [EDGE-artist-lookup-42] [EDGE-artist-lookup-43]
    public void Wiring_LogSummaryHasRejectedByCode()
    {
        InOrder(Flow, "ArtistLookupRun.RunAsync(", "Logger.LogInfo(\"Look up artists: {Songs}", "results.RejectedText", "ArtistLookup_Refused", "results.StopCode");
        Assert.Contains("RejectedByCode", Src("Tools/ArtistLookupRun.cs"));
    }

    [Fact] // [AC-artist-lookup-6] [EDGE-artist-lookup-23]
    public void Wiring_ConfirmBeforeChange()
    {
        InOrder(Flow, "ArtistLookupRun.RunAsync(", "ArtistLookupText.Confirm(", "if (choice == ContentDialogResult.None", "ApplyRenamePlan(", "WriteTagsIntoSongs(");
        InOrder(Flow, "choice == ContentDialogResult.Secondary", "CheckMod(modKey);", "WriteTagsIntoSongs(");
    }

    [Fact] // [AC-artist-lookup-7] [EDGE-artist-lookup-24] [EDGE-artist-lookup-28] [EDGE-artist-lookup-40]
    public void Wiring_ApplyReusesRenamePath()
    {
        string apply = Method(Src("ui/MainWindow.TagRename.cs"), "private RenameApplyResult ApplyRenamePlan(");
        InOrder(apply, "CheckMod(modKey)", "StatsRename.ApplyOne(pl, plan.Names, Playlist.GetScdPath", "requireSamePlaylist: true");
        Assert.Contains("StatsRename.Revert", apply);
        InOrder(apply, "using (snapshots.Enter()) pl.Save();", "renamed += changes.Count;", "saved.AddRange(changes);");
        string afterSave = apply[apply.IndexOf("saved.AddRange(changes);", StringComparison.Ordinal)..];
        Assert.DoesNotContain("saved.", afterSave[afterSave.IndexOf("catch", StringComparison.Ordinal)..]);
        Assert.Contains("ApplyRenamePlan(plan, modKey, errors, ct)", Method(Src("ui/MainWindow.TagRename.cs"), "Task RunRenameFromTagsAsync("));

        Assert.Contains("rel => AiScoreCache.Key(SongTagCache.FullPathOf(rel, modRoot))", Flow);
        Assert.Contains("WriteTagsIntoSongs(plan.ToWrite, modRoot, runRoot, gens, errors, ", Flow);
        InOrder(Flow, "BackupDrive.SongFilesRoot", "PenumbraMeta.SnapshotFolderNameForMod()", "ArtistLookupText.Confirm(");
        InOrder(Flow, "ApplyRenamePlan(", "if (applied.Saved.Count > 0)", "runRoot + \".renames.txt\"", "ArtistLookupText.RenameList(applied.Saved)", "catch (Exception ex) when", "Logger.LogWarn(");
    }

    [Fact] // [AC-artist-lookup-4] [EDGE-artist-lookup-30] [EDGE-artist-lookup-45] [EDGE-artist-lookup-52]
    public void Wiring_ContainsWordRunShared()
    {
        string src = Src("Tools/ArtistMatch.cs");
        Assert.Single(Regex.Matches(src, Regex.Escape("static bool ContainsWordRun(")));
        string agree = Method(src, "public static bool Agree("), names = Method(src, "public static bool NamesArtist("), helper = Method(src, "static bool ContainsWordRun(");
        Assert.Contains("ContainsWordRun(", agree);
        Assert.Contains("ContainsWordRun(", names);
        Assert.DoesNotContain("while (n <", names);
        Assert.DoesNotContain("StopWords", helper);
        Assert.Contains("StopWords", agree);
    }

    private static readonly string[] NewKeys =
    [
        "Menu_LookUpArtists", "Summary_LookUpArtists", "ArtistLookup_AlreadyRunning", "ArtistLookup_NoKey", "ArtistLookup_NoFpcalc",
        "ArtistLookup_NothingToLookUp", "ArtistLookup_Consent_Title", "ArtistLookup_Consent", "ArtistLookup_Consent_Continue", "Prog_ArtistLookup",
        "ArtistLookup_Confirm", "ArtistLookup_Example", "ArtistLookup_FilesWarning", "ArtistLookup_RenameAndSave", "ArtistLookup_NoMatches",
        "ArtistLookup_Renamed", "ArtistLookup_RenameList", "ArtistLookup_Stopped", "ArtistLookup_InvalidKey", "ArtistLookup_Refused", "ArtistLookup_Unreachable",
        .. Enum.GetValues<ArtistSkip>().Where(s => s != ArtistSkip.NameTaken).Select(s => "ArtistLookup_Skip_" + s),
    ];

    private static Dictionary<string, string> Resw(string locale) => XDocument.Load(Path.Combine(Root, "Strings", locale, "Resources.resw")).Root!
        .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => d.Element("value")!.Value);

    private static string Holes(string s) => string.Join(",", Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Order());

    [Fact] // [AC-artist-lookup-10]
    public void NewKeys_InAllSevenLocales_AndReadme()
    {
        var en = Resw("en-US");
        foreach (var locale in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "nl-NL", "sv-SE", "zh-Hans" })
        {
            var strings = Resw(locale);
            foreach (var key in NewKeys)
            {
                Assert.True(strings.TryGetValue(key, out var value) && value.Trim().Length > 0, $"{locale} {key}");
                Assert.Equal(Holes(en[key]), Holes(value!));
                Assert.DoesNotMatch(NoAiWords, value);
            }
        }
        string readme = Src("README.md");
        string para = readme.Split('\n').Single(l => l.StartsWith("Look up artists.", StringComparison.Ordinal));
        Assert.Contains("audio fingerprint", para);
        Assert.Contains("AcoustID", para);
        Assert.Contains("backed up", para);
        Assert.DoesNotMatch(NoAiWords, para);
    }

    // AI, and its German, Spanish/French and Chinese forms
    private const string NoAiWords = @"\b(AI|KI|IA)\b|人工智能";

    [Fact] // [AC-artist-lookup-4] matching never touches an AI model or service
    public void NoAi_InLookupCode()
    {
        foreach (var file in new[] { "Tools/ArtistMatch.cs", "Tools/AcoustIdClient.cs", "Tools/ArtistLookupRun.cs", "Tools/ArtistLookupPlan.cs" })
        {
            string src = Src(file);
            foreach (var word in new[] { "Sonics", "AiScore", "Onnx", "OpenAI", "Anthropic", "Claude", "LLM", "Gpt" })
                Assert.DoesNotContain(word, src, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // [AC-artist-lookup-9] [EDGE-artist-lookup-34]
    public void Workflows_InjectSecret()
    {
        foreach (var file in new[] { "release.yml", "testing-release.yml" })
        {
            string yml = Src(Path.Combine(".github", "workflows", file)).Replace("\r\n", "\n");
            string publish = yml[yml.IndexOf("- name: Publish application", StringComparison.Ordinal)..];
            publish = publish[..publish.IndexOf("dotnet publish", StringComparison.Ordinal)];
            Assert.Contains("ACOUSTID_KEY: ${{ secrets.ACOUSTID_KEY }}", publish);
            string check = yml[yml.IndexOf("- name: Check AcoustID key", StringComparison.Ordinal)..yml.IndexOf("- name: Publish application", StringComparison.Ordinal)];
            Assert.Contains("ACOUSTID_KEY: ${{ secrets.ACOUSTID_KEY }}", check);
            Assert.Contains("$env:ACOUSTID_KEY", check);
            Assert.Contains("::warning::", check);
            foreach (var line in yml.Split('\n').Select(l => l.Trim()))
                if (line.StartsWith("if:", StringComparison.Ordinal) || line.StartsWith("- if:", StringComparison.Ordinal))
                    Assert.DoesNotContain("secrets.", line);
        }
    }

    private static string? UserKey()
    {
        string? key = Environment.GetEnvironmentVariable("ACOUSTID_KEY");
        if (string.IsNullOrWhiteSpace(key) && OperatingSystem.IsWindows())
            key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Environment")?.GetValue("ACOUSTID_KEY") as string;
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    private static string Git(string args)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root };
        foreach (var a in args.Split(' ')) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output;
    }

    [SkippableFact] // [AC-artist-lookup-9] [EDGE-artist-lookup-33]
    public void Key_NeverCommitted()
    {
        string csproj = Src("Pickles Playlist Editor.csproj");
        Assert.Contains("$(ACOUSTID_KEY)", csproj);
        Assert.Contains("GetRegistryValue('HKEY_CURRENT_USER\\Environment','ACOUSTID_KEY')", csproj);
        Assert.Contains("AssemblyMetadataAttribute", csproj);

        string? key = UserKey();
        Skip.If(key == null, "no ACOUSTID_KEY on this machine");
        string files;
        try { files = Git("ls-files -z"); }
        catch (System.ComponentModel.Win32Exception) { throw new SkipException("git not available"); }
        var hits = new List<string>();
        foreach (var rel in files.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            string full = Path.Combine(Root, rel);
            if (!File.Exists(full) || new FileInfo(full).Length > 64 << 20) continue;
            if (File.ReadAllText(full).Contains(key!, StringComparison.Ordinal)) hits.Add(rel); // the key itself is never printed
        }
        Assert.True(hits.Count == 0, "the AcoustID key is in: " + string.Join(", ", hits));
    }

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [SkippableFact] // [AC-artist-lookup-10]
    public void Fpcalc_IsPinnedTrackedBuild()
    {
        Assert.Contains("<None Update=\"fpcalc.exe\">", Src("Pickles Playlist Editor.csproj"));
        string notices = Src("THIRD-PARTY-NOTICES.md");
        string entry = notices[notices.IndexOf("## Chromaprint", StringComparison.Ordinal)..];
        entry = entry[..entry.IndexOf("\n## ", 3, StringComparison.Ordinal)];
        Assert.Contains("1.6.2", entry);
        Assert.Contains(FpcalcZipSha, entry);
        Assert.Matches(@"Source: \S*tree/v1\.6\.2", entry);
        Assert.True(File.Exists(Path.Combine(Root, "licenses", "Chromaprint-LICENSE.txt")));

        Skip.IfNot(File.Exists(Path.Combine(Root, "fpcalc.exe")), "fpcalc.exe not in this checkout");
        Assert.Equal(FpcalcExeSha, Sha(Path.Combine(Root, "fpcalc.exe")));
        Assert.Equal(FpcalcExeSha, Sha(Fpcalc.ExePath));
        string tracked;
        try { tracked = Git("ls-files fpcalc.exe"); }
        catch (System.ComponentModel.Win32Exception) { throw new SkipException("git not available"); }
        Assert.Equal("fpcalc.exe", tracked.Trim());
    }

    [Fact] // [AC-artist-lookup-10]
    public void CheckBuildOutput_CoversFpcalc()
    {
        string script = Src(Path.Combine("devtools", "CheckBuildOutput.ps1"));
        Assert.Contains("fpcalc.exe", script);
        Assert.Contains(FpcalcExeSha, script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Chromaprint-LICENSE.txt", script);
        Assert.Matches(@"(?i)fpcalc[^\n]*x64|x64[^\n]*fpcalc|0x8664", script);
    }
}
