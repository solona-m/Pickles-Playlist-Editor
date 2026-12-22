using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Tools;
using Pickles_Playlist_Editor.Utils;
using Xunit;

namespace ScdAudioTests;

/// <summary>Look up artists: matching, the AcoustID client, the run, the cache, the plan and the text, without fpcalc or the network.</summary>
public sealed class ArtistLookupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scd-audio-tests", "lookup-" + Guid.NewGuid().ToString("N"));

    public ArtistLookupTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static StatsEntry E(string name, string rel = "a.scd", string playlist = "Pop") => new(playlist, rel, StatsPlan.RelKeyOf(rel), name, false);

    private static AcoustIdRecording R(double score, string title, string artist) => new(score, title, artist);

    private static string En(string key) => NameFromTagsTests.En(key);

    // ── Selection and matching ──

    [Fact] // [AC-artist-lookup-1] [EDGE-artist-lookup-1] [EDGE-artist-lookup-2] [EDGE-artist-lookup-12]
    public void Select_TitleOnlyWithoutArtist()
    {
        var tags = new Dictionary<string, SongTags?>
        {
            ["real.scd"] = new SongTags("Someone", "", "Real"),
            ["unk.scd"] = new SongTags("Unknown", "", "Unk"),
            ["va.scd"] = new SongTags("Various Artists", "", "VA"),
            ["mb.scd"] = new SongTags("[unknown]", "", "MB"),
            ["blank.scd"] = new SongTags("  ", "", "Blank"),
        };
        var entries = new[]
        {
            E("Song - Artist (120 BPM)", "named.scd"), E("Real", "real.scd"), E("Unk", "unk.scd"), E("VA", "va.scd"), E("MB", "mb.scd"),
            E("Blank", "blank.scd"), E("Unreadable", "none.scd"), E("Track 03", "t.scd"), E("(Intro)", "i.scd"), E("A x B", "m.scd"),
            E("Off", "off.scd"), E("Default", "def.scd"),
        };
        var sel = ArtistLookupPlan.Select(entries, rel => tags.GetValueOrDefault(rel));

        Assert.Equal(new[] { "Unk", "VA", "MB", "Blank", "Unreadable" }, sel.Candidates.Select(c => c.Title));
        Assert.Equal(1, sel.NotTitleOnly);
        Assert.Equal(1, sel.HasArtist);
        Assert.Equal(4, sel.NoUsableTitle);
        Assert.Equal(1, sel.Mashup);
        // Rename from tags still names a "Various Artists" song as before
        Assert.Equal("Song - Various Artists", SongTagNaming.NameFrom(new SongTags("Various Artists", "", "Song")));
    }

    // Expected values from the r7 Python reference (match.py's norm with the r7 agree), NFC inputs.
    private static void AgreeFourWays(string a, string b, bool expected)
    {
        Assert.Equal(expected, ArtistMatch.Agree(a, b));
        Assert.Equal(expected, ArtistMatch.Agree(b, a));
        string da = a.Normalize(NormalizationForm.FormD), db = b.Normalize(NormalizationForm.FormD);
        Assert.Equal(expected, ArtistMatch.Agree(da, db));
        Assert.Equal(expected, ArtistMatch.Agree(db, da));
    }

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-8]
    [InlineData("Escape", "Escape (The Pina Colada Song)")]
    [InlineData("Stay like this forever", "Stay Like This")]
    [InlineData("Sweet Dreams", "Sweet Dream")]
    public void Agree_PartialTitlesAgree(string a, string b) => AgreeFourWays(a, b, true);

    [Theory] // [AC-artist-lookup-4] [AC-artist-lookup-5] [EDGE-artist-lookup-44]
    [InlineData("I", "Lie To Me")]
    [InlineData("U", "Run Away")]
    [InlineData("1", "10 Years Gone")]
    [InlineData("The One", "The End")]
    [InlineData("Intro", "Outro")]
    [InlineData("Love", "Glove")]
    [InlineData("Hero", "Superheroes")]
    [InlineData("Hello", "Hell")]
    [InlineData("22", "2002")]
    [InlineData("夜", "夜に駆ける")]
    [InlineData("Go", "Go Go")]
    [InlineData("Up", "Upside Down")]
    public void Agree_ShortTitlesNeedWholeWords(string a, string b) => AgreeFourWays(a, b, false);

    [Fact] // [AC-artist-lookup-4] [EDGE-artist-lookup-44]
    public void Decide_ShortTitleNoFalseMatch()
    {
        foreach (var (ours, theirs) in new[] { ("I", "Lie To Me"), ("U", "Run Away"), ("1", "10 Years Gone"), ("夜", "夜に駆ける"), ("The", "The End") })
            Assert.Equal(ArtistSkip.NoAgreeingTitle, ArtistMatch.Decide(ours, [R(0.9, theirs, "X")]).Skip);
        Assert.Equal(ArtistDecision.Matched("A"), ArtistMatch.Decide("Hello", [R(0.98, "Hello", "A"), R(0.98, "Hell", "B")]));
    }

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-45]
    [InlineData("Abc", "Abc Def", true)]
    [InlineData("Abcdef", "Abcdeg", true)]
    [InlineData("Abcdefgh", "Abcdefghwxyz", true)]
    [InlineData("Abcdefghij", "Abcdefghiwxyzq", true)]
    [InlineData("Blinding Lights", "Blinded Light", true)]
    [InlineData("Without You", "Without Me", true)]
    [InlineData("Of The Night", "In The Night", true)]
    [InlineData("Heart of Glass", "Glass Heart", true)]
    [InlineData("Red Blue Green Pink", "Red Blue Black White", true)]
    [InlineData("Abc", "Abcdef", false)]
    [InlineData("Lov", "Lovely", false)]
    [InlineData("𠮷𠮷", "𠮷𠮷 abc", false)]
    [InlineData("Toxic", "Toxik", false)]
    [InlineData("Lovers", "Lover", false)]
    [InlineData("Abcdefgh", "Abcdefgwxyz", false)]
    [InlineData("Abcdefghi", "Abcdefxyz", false)]
    [InlineData("Lose You", "Lose Yourself", false)]
    [InlineData("Abcdefghij", "Abcdefghiwxyzqr", false)]
    [InlineData("Abcdefghij", "Abcdefgxyz", false)]
    [InlineData("In The End", "In The Air", false)]
    [InlineData("Love Me Like You Do Now", "Love You Forever Baby Please", false)]
    public void Agree_R5Boundaries(string a, string b, bool expected) => AgreeFourWays(a, b, expected);

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-52]
    [InlineData("All Of Me", "All Of You", false)]
    [InlineData("Back To You", "Back To Black", false)]
    [InlineData("I Love You", "You Love Me", true)]
    [InlineData("Shape of You", "You Shape", true)]
    [InlineData("Dancing Queen", "Queen Dancing", true)]
    public void Agree_StopwordsIgnoredInSharedWords(string a, string b, bool expected) => AgreeFourWays(a, b, expected);

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-52]
    [InlineData("The", "The End", false)]
    [InlineData("And", "Me And You", false)]
    [InlineData("Of The", "Of The Night", false)]
    [InlineData("The", "Under the Bridge", false)]
    [InlineData("On and On", "On and On and On", false)]
    [InlineData("The Of", "The Of Me", false)]
    [InlineData("The And", "Of The And", false)]
    [InlineData("On & On", "On and On", false)]
    [InlineData("The", "The", true)]
    [InlineData("The The", "The The", true)]
    public void Agree_StopwordOnlyTitlesNeedEquality(string a, string b, bool expected) => AgreeFourWays(a, b, expected);

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-53]
    [InlineData("群青", "群青 TV size", false)]
    [InlineData("世界の終わりに花束を", "世界の終わりと始まり", false)]
    [InlineData("夜に駆ける", "夜に駆ける【TV size】", true)]
    [InlineData("夜に駆ける", "夜に駆ける (Remix)", true)]
    public void Agree_NoSpaceScripts(string a, string b, bool expected) => AgreeFourWays(a, b, expected);

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-54] accepted residual: the fingerprint score is the guard
    [InlineData("Love", "Crazy In Love")]
    [InlineData("Run", "Run Away")]
    [InlineData("Stay like this forever", "Forever (Stay Like This)")]
    public void Agree_OneWordContainmentAccepted(string a, string b)
    {
        AgreeFourWays(a, b, true);
        Assert.Equal(ArtistDecision.Matched("X"), ArtistMatch.Decide("Love", [R(0.9, "Crazy In Love", "X")]));
    }

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-8] [EDGE-artist-lookup-9] [EDGE-artist-lookup-39]
    [InlineData("Often", "Often (Kygo remix)", true)]
    [InlineData("Feel like a woman", "Man! I Feel Like a Woman!", true)]
    [InlineData("Havana", "Havana", true)]
    [InlineData("Thriler", "Thriller", true)]
    [InlineData("Go", "Go Go", false)]
    [InlineData("Up", "Upside Down", false)]
    [InlineData("Toxic [Live]", "Toxic", true)]
    [InlineData("Song feat. Someone", "Song", true)]
    [InlineData("Song ft. X", "Song", true)]
    [InlineData("Hello", "Goodbye", false)]
    [InlineData("(Intro)", "Intro", false)]
    [InlineData("[E5]", "Anything", false)]
    [InlineData("Café", "Cafe", false)]
    [InlineData("Résumé", "Resume", false)]
    [InlineData("Ünïcödé", "Unicode", false)]
    [InlineData("夜に駆ける", "夜に駆ける (Remix)", true)]
    [InlineData("夜に駆ける", "群青", false)]
    [InlineData("Straße", "Strasse", false)]
    [InlineData("İstanbul", "istanbul", true)]
    [InlineData("🔥 Fire 🔥", "Fire", true)]
    [InlineData("Rock'n'Roll", "Rock n Roll", true)]
    [InlineData("Mr. Brightside", "Mr Brightside", true)]
    [InlineData("Remix", "Remix", false)]
    [InlineData("Don't Stop Me Now", "Dont Stop Me Now", true)]
    [InlineData("The Edit", "Edit", false)]
    [InlineData("Mixtape", "Mix Tape", false)]
    [InlineData("ΟΔΟΣ", "οδος", true)]
    [InlineData("Blue (Da Ba Dee)", "Blue", true)]
    [InlineData("One More Time", "One More Time - Radio Edit", true)]
    [InlineData("feat.x", "x", true)]
    public void Agree_MatchesPythonParity(string ours, string theirs, bool expected)
    {
        Assert.Equal(expected, ArtistMatch.Agree(ours, theirs));
        // NFD input agrees exactly as its NFC twin does
        Assert.Equal(expected, ArtistMatch.Agree(ours.Normalize(NormalizationForm.FormD), theirs.Normalize(NormalizationForm.FormD)));
    }

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-39]
    [InlineData("Often (Kygo remix)", "often")]
    [InlineData("Song feat. Someone", "song someone")]
    [InlineData("İstanbul", "i stanbul")]
    [InlineData("🔥 Fire 🔥", "fire")]
    [InlineData("Café", "café")]
    [InlineData("Straße", "straße")]
    [InlineData("Rock'n'Roll", "rock'n'roll")]
    [InlineData("feat.x", "x")]
    [InlineData("夜に駆ける (Remix)", "夜に駆ける")]
    [InlineData("Mr. Brightside", "mr brightside")]
    [InlineData("𠀀𠀁 (Remix)", "𠀀𠀁")]
    public void Norm_MatchesPython(string input, string expected) => Assert.Equal(expected, ArtistMatch.Norm(input));

    [Fact] // [EDGE-artist-lookup-39] pinned divergence: Python lowers a final sigma to "ς", .NET to "σ"
    public void Norm_GreekFinalSigma_Divergence() => Assert.Equal("οδοσ", ArtistMatch.Norm("ΟΔΟΣ"));

    [Fact] // [EDGE-artist-lookup-39] pinned divergence: the noise lookarounds see UTF-16, so a non-BMP letter right before "remix" is a boundary here; Python keeps "𠀀remix"
    public void Norm_NonBmpBeforeNoise_Divergence() => Assert.Equal("𠀀", ArtistMatch.Norm("𠀀remix"));

    [Theory] // [AC-artist-lookup-4] difflib.SequenceMatcher(None, a, b).ratio()
    [InlineData("abcd", "bcde", 0.75)]
    [InlineData("thriler", "thriller", 0.9333333333333333)]
    [InlineData("abc", "xyz", 0.0)]
    [InlineData("aaab", "ab", 0.6666666666666666)]
    [InlineData("夜に駆ける", "夜に駆けろ", 0.8)]
    [InlineData("𠀀𠀁b", "𠀀𠀁c", 0.6666666666666666)]
    [InlineData("abxcd", "abcd", 0.8888888888888888)]
    [InlineData("tide", "diet", 0.25)]
    public void SequenceRatio_MatchesDifflib(string a, string b, double expected) => Assert.Equal(expected, ArtistMatch.SequenceRatio(a, b), 12);

    [Fact] // [AC-artist-lookup-4] [EDGE-artist-lookup-7]
    public void Decide_ScoreThreshold()
    {
        Assert.Equal(ArtistDecision.Matched("A"), ArtistMatch.Decide("Song", [R(0.85, "Song", "A")]));
        Assert.Equal(ArtistDecision.Skipped(ArtistSkip.NotFound), ArtistMatch.Decide("Song", [R(0.849, "Song", "A")]));
        Assert.Equal(ArtistDecision.Skipped(ArtistSkip.NotFound), ArtistMatch.Decide("Song", []));
    }

    [Fact] // [AC-artist-lookup-5] [EDGE-artist-lookup-5] [EDGE-artist-lookup-6]
    public void Decide_Buckets()
    {
        Assert.Equal(ArtistSkip.SeveralArtists, ArtistMatch.Decide("Song", [R(0.9, "Song", "Abba"), R(0.9, "Song", "ABBA")]).Skip);
        Assert.Equal(ArtistSkip.SeveralArtists, ArtistMatch.Decide("Song", [R(0.9, "Song", "A & B"), R(0.9, "Song", "A and B")]).Skip);
        Assert.Equal(ArtistSkip.NoAgreeingTitle, ArtistMatch.Decide("Song", [R(0.95, "Completely Different", "A")]).Skip);
        // a weak recording that disagrees doesn't count
        Assert.Equal(ArtistDecision.Matched("A"), ArtistMatch.Decide("Song", [R(0.9, "Song (Remix)", "A"), R(0.5, "Song", "B")]));
        Assert.Equal(ArtistDecision.Matched("A"), ArtistMatch.Decide("Song", [R(0.9, "Song", "A"), R(0.9, "Song", "A")]));
    }

    public static TheoryData<string> Placeholders =>
        ["[unknown]", "[anonymous]", "[no artist]", "[traditional]", "[dialogue]", "[data]", "Various Artists", "Unknown", "Unknown Artist"];

    [Theory] // [AC-artist-lookup-4] [EDGE-artist-lookup-38]
    [MemberData(nameof(Placeholders))]
    public void Decide_DropsPlaceholderArtists(string placeholder)
    {
        Assert.True(SongTagNaming.IsPlaceholderCredit(placeholder));
        Assert.True(SongTagNaming.IsPlaceholderCredit(" " + placeholder.ToUpperInvariant() + " "));
        Assert.Equal(ArtistDecision.Matched("Real"), ArtistMatch.Decide("Song", [R(0.95, "Song", placeholder), R(0.9, "Song", "Real")]));
        Assert.Equal(ArtistSkip.NotFound, ArtistMatch.Decide("Song", [R(0.95, "Song", placeholder)]).Skip);
        Assert.False(SongTagNaming.IsPlaceholderCredit("Unknown Mortal Orchestra"));
        Assert.DoesNotContain("ArtistMatch", File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils", "SongTagNaming.cs")));
    }

    [Theory] // [AC-artist-lookup-5] [EDGE-artist-lookup-30]
    [InlineData("Sports Car (Tate Mcrae)", "Tate McRae", true)]
    [InlineData("When I'm gone (Eminem remix)", "Eminem", true)]
    [InlineData("Escapade (Janet Jackson) (Remix)", "Janet Jackson", true)]
    [InlineData("Song (The The remix)", "The The", true)]
    [InlineData("Song – Artist", "Artist", true)]
    [InlineData("Queen of Hearts", "Queen", true)] // skipped by design: the safe side
    [InlineData("Iron Maiden", "Iron Maiden", false)]
    [InlineData("Dancing Queen", "ABBA", false)]
    [InlineData("Eminence", "Eminem", false)]
    public void NamesArtist_Vectors(string title, string artist, bool expected)
    {
        Assert.Equal(expected, ArtistMatch.NamesArtist(title, artist));
        if (expected) Assert.Equal(ArtistSkip.NamesArtist, ArtistMatch.Decide(title, [R(0.95, title, artist)]).Skip);
    }

    [Theory] // [AC-artist-lookup-5] [EDGE-artist-lookup-4]
    [InlineData("HOTS 4 U x Wild Thing", true)]
    [InlineData("Song vs Other", true)]
    [InlineData("Song vs. Other", true)]
    [InlineData("Summer Mashup", true)]
    [InlineData("80s mash-up", true)]
    [InlineData("Smash", false)]
    [InlineData("Xylophone", false)]
    [InlineData("Max", false)]
    public void IsMashup_Cases(string title, bool expected) => Assert.Equal(expected, ArtistMatch.IsMashup(title));

    [Theory] // [EDGE-artist-lookup-31] [EDGE-artist-lookup-1] [EDGE-artist-lookup-51]
    [InlineData("My Song (120 BPM) [8A Am] (00:03:20)", "My Song")]
    [InlineData("My  Song [E5] Live", "My Song Live")]
    [InlineData("Song - Artist", null)]
    [InlineData("- Song", null)]
    [InlineData("Song -", null)]
    [InlineData("Song –", null)]
    [InlineData("– Song", null)]
    [InlineData("Song - (120 BPM)", null)]
    [InlineData("Song-Title", "Song-Title")]
    public void TitleOf_Cases(string name, string? expected) => Assert.Equal(expected, ArtistMatch.TitleOf(name));

    // ── Fingerprint and lookup ──

    private sealed class FakeHandler(Func<int, HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body, DateTime At)> Seen { get; } = [];
        public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Seen.Add((request, body, Clock()));
            return respond(Seen.Count, request);
        }
    }

    private static HttpResponseMessage Json(int status, string json) => new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Error(int code) => $"{{\"status\":\"error\",\"error\":{{\"code\":{code},\"message\":\"m\"}}}}";

    private const string OkEmpty = "{\"status\":\"ok\",\"results\":[]}";

    private sealed class FakeTime
    {
        public DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        public List<TimeSpan> Delays { get; } = [];

        public Task Delay(TimeSpan t, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Delays.Add(t);
            Now += t;
            return Task.CompletedTask;
        }
    }

    private static (AcoustIdClient Client, FakeHandler Handler, FakeTime Time) Client(Func<int, HttpRequestMessage, HttpResponseMessage> respond, string key = "KEY123")
    {
        var time = new FakeTime();
        var handler = new FakeHandler(respond) { Clock = () => time.Now };
        return (new AcoustIdClient(key, handler, time.Delay, () => time.Now), handler, time);
    }

    [Fact] // [AC-artist-lookup-3] [EDGE-artist-lookup-21]
    public async Task Pacer_ThreePerSecond()
    {
        // every third request fails once, so retries count too
        var (client, handler, _) = Client((n, _) => n % 3 == 0 ? Json(503, "") : Json(200, OkEmpty));
        for (int i = 0; i < 10; i++) await client.LookupAsync(10, "fp", CancellationToken.None);
        Assert.True(handler.Seen.Count > 10);
        for (int i = 1; i < handler.Seen.Count; i++)
            Assert.True(handler.Seen[i].At - handler.Seen[i - 1].At >= AcoustIdClient.MinGap, $"request {i} too soon");
    }

    [Theory] // [AC-artist-lookup-3] [AC-artist-lookup-9] [EDGE-artist-lookup-7] [EDGE-artist-lookup-19] [EDGE-artist-lookup-20] [EDGE-artist-lookup-36]
    [InlineData(200, null, true, AcoustIdClient.Verdict.Ok)]
    [InlineData(200, 5, false, AcoustIdClient.Verdict.Transient)]
    [InlineData(400, 13, false, AcoustIdClient.Verdict.Transient)]
    [InlineData(503, 14, false, AcoustIdClient.Verdict.Transient)]
    [InlineData(429, null, false, AcoustIdClient.Verdict.Transient)]
    [InlineData(503, null, false, AcoustIdClient.Verdict.Transient)]
    [InlineData(0, null, false, AcoustIdClient.Verdict.Transient)]
    [InlineData(400, 4, false, AcoustIdClient.Verdict.InvalidKey)]
    [InlineData(200, 4, false, AcoustIdClient.Verdict.InvalidKey)]
    [InlineData(400, 17, false, AcoustIdClient.Verdict.InvalidKey)]
    [InlineData(400, 18, false, AcoustIdClient.Verdict.NotFound)]
    [InlineData(400, 1, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 2, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 6, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 7, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 9, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 10, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 11, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 12, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(200, 12, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 15, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 16, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 20, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 21, false, AcoustIdClient.Verdict.Refused)]
    [InlineData(400, 3, false, AcoustIdClient.Verdict.Rejected)]
    [InlineData(400, 8, false, AcoustIdClient.Verdict.Rejected)]
    [InlineData(400, 19, false, AcoustIdClient.Verdict.Rejected)]
    [InlineData(400, 99, false, AcoustIdClient.Verdict.Rejected)]
    [InlineData(404, null, false, AcoustIdClient.Verdict.Rejected)]
    [InlineData(200, null, false, AcoustIdClient.Verdict.Rejected)] // malformed or oversized body
    internal void Client_ClassifiesByErrorCode(int status, int? code, bool ok, AcoustIdClient.Verdict expected) =>
        Assert.Equal(expected, AcoustIdClient.Classify(status, code, ok));

    [Fact] // [AC-artist-lookup-3] [AC-artist-lookup-9] [EDGE-artist-lookup-19] [EDGE-artist-lookup-20] [EDGE-artist-lookup-36] [EDGE-artist-lookup-43]
    public async Task Client_RetriesOnlyTransient()
    {
        async Task<(AcoustIdResponse R, int Attempts, List<TimeSpan> Delays)> Run(Func<int, HttpRequestMessage, HttpResponseMessage> respond)
        {
            var (client, handler, time) = Client(respond);
            var r = await client.LookupAsync(10, "fp", CancellationToken.None);
            return (r, handler.Seen.Count, time.Delays.Where(d => d >= TimeSpan.FromSeconds(1)).ToList());
        }

        var a = await Run((n, _) => n switch { 1 => Json(503, ""), 2 => Json(429, ""), _ => Json(200, OkEmpty) });
        Assert.Equal((AcoustIdStatus.Ok, 3), (a.R.Status, a.Attempts));
        Assert.Equal(new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) }, a.Delays);

        var b = await Run((_, _) => Json(200, Error(14)));
        Assert.Equal((AcoustIdStatus.Unreachable, 3), (b.R.Status, b.Attempts));
        var net = await Run((_, _) => throw new HttpRequestException("down"));
        Assert.Equal((AcoustIdStatus.Unreachable, 3), (net.R.Status, net.Attempts));
        var timeout = await Run((_, _) => throw new TaskCanceledException("timeout", new TimeoutException()));
        Assert.Equal((AcoustIdStatus.Unreachable, 3), (timeout.R.Status, timeout.Attempts));

        foreach (var (status, code, expected) in new[]
        {
            (400, 4, AcoustIdStatus.InvalidKey), (200, 4, AcoustIdStatus.InvalidKey), (400, 17, AcoustIdStatus.InvalidKey),
            (400, 18, AcoustIdStatus.NotFound), (400, 2, AcoustIdStatus.Refused), (200, 12, AcoustIdStatus.Refused),
            (400, 3, AcoustIdStatus.Rejected), (400, 8, AcoustIdStatus.Rejected), (400, 19, AcoustIdStatus.Rejected), (400, 99, AcoustIdStatus.Rejected),
        })
        {
            var r = await Run((_, _) => Json(status, Error(code)));
            Assert.Equal((expected, 1, code), (r.R.Status, r.Attempts, r.R.ErrorCode!.Value));
        }
        var invalid = await Run((_, _) => Json(400, "{\"status\":\"error\",\"error\":{\"code\":4,\"message\":\"invalid API key\"}}"));
        Assert.Equal(AcoustIdStatus.InvalidKey, invalid.R.Status);
        var nobody = await Run((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Equal((AcoustIdStatus.Rejected, 1, 404), (nobody.R.Status, nobody.Attempts, nobody.R.HttpStatus));
        var junk = await Run((_, _) => Json(200, "<html>not json"));
        Assert.Equal((AcoustIdStatus.Rejected, 1), (junk.R.Status, junk.Attempts));

        Assert.Contains("Update the app", En("ArtistLookup_InvalidKey"));
        Assert.Contains("Update the app", En("ArtistLookup_Refused"));
    }

    [Fact] // [EDGE-artist-lookup-33]
    public async Task Client_KeyOnlyInBody()
    {
        string key = "k" + Guid.NewGuid().ToString("N")[..12];
        var (client, handler, _) = Client((n, _) => n == 1 ? throw new HttpRequestException("down") : Json(200, OkEmpty), key);
        await client.LookupAsync(123, "AQADtE", CancellationToken.None);

        var (request, body, _) = handler.Seen[^1];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(AcoustIdClient.Endpoint, request.RequestUri!.ToString());
        Assert.DoesNotContain(key, request.RequestUri.ToString());
        Assert.Equal($"client={key}&meta=recordings&duration=123&fingerprint=AQADtE&format=json", body);
        Assert.StartsWith("PicklesPlaylistEditor/", request.Headers.UserAgent.ToString());
        // the failed first request logged a warning; the key never reaches the log
        Assert.DoesNotContain(key, ReadShared(Logger.LogFilePath));
        Assert.DoesNotContain("_key", Between(File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Tools", "AcoustIdClient.cs")), "Logger.", ";"));
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(fs).ReadToEnd();
    }

    private static string Between(string s, string start, string end)
    {
        var sb = new StringBuilder();
        for (int i = s.IndexOf(start, StringComparison.Ordinal); i >= 0; i = s.IndexOf(start, i + 1, StringComparison.Ordinal))
            sb.Append(s[i..s.IndexOf(end, i, StringComparison.Ordinal)]).Append('\n');
        return sb.ToString();
    }

    private sealed class NoLengthStream(long size) : Stream
    {
        private long _left = size;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, _left);
            Array.Fill(buffer, (byte)' ', offset, n);
            _left -= n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact] // [EDGE-artist-lookup-36] a body with no length is capped while it streams
    public async Task Client_StreamedBodyCapped()
    {
        var (client, handler, _) = Client((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NoLengthStream(AcoustIdClient.MaxResponseBytes + 10)) });
        var r = await client.LookupAsync(10, "fp", CancellationToken.None);
        Assert.Equal((AcoustIdStatus.Rejected, 1), (r.Status, handler.Seen.Count));
    }

    [Fact] // [EDGE-artist-lookup-20] request warnings stop after 10 per run
    public async Task Client_WarningsCapped()
    {
        var (client, handler, _) = Client((_, _) => throw new HttpRequestException("down"));
        for (int i = 0; i < 6; i++) await client.LookupAsync(10, "fp", CancellationToken.None);
        Assert.Equal(18, handler.Seen.Count);
        Assert.Equal(10, client.LoggedWarnings);
        Assert.Contains("if (Interlocked.Increment(ref _warnings) <= MaxWarnings)", File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Tools", "AcoustIdClient.cs")));
    }

    private static string Body(params string[] results) => $"{{\"status\":\"ok\",\"results\":[{string.Join(",", results)}]}}";
    private static string Rec(string title, string artist) => $"{{\"title\":\"{title}\",\"artists\":[{{\"name\":\"{artist}\"}}]}}";

    [Fact] // [EDGE-artist-lookup-46]
    public void Client_Parse_SkipsNonFiniteScore()
    {
        var p = AcoustIdClient.Parse(Body($"{{\"score\":1e400,\"recordings\":[{Rec("T", "A")}]}}", $"{{\"score\":0.9,\"recordings\":[{Rec("U", "B")}]}}"))!;
        Assert.True(p.Ok);
        Assert.Equal(new[] { R(0.9, "U", "B") }, p.Recordings);
    }

    [Fact] // [EDGE-artist-lookup-47]
    public void Client_Parse_SkipsMalformedResultOnly()
    {
        var p = AcoustIdClient.Parse(Body("\"junk\"", $"{{\"score\":\"0.9\",\"recordings\":[{Rec("S", "X")}]}}", $"{{\"recordings\":[{Rec("N", "X")}]}}",
            "{\"score\":0.9,\"recordings\":{}}", $"{{\"score\":0.9,\"recordings\":[\"junk\",{Rec("T", "A")}]}}", $"{{\"score\":0.95,\"recordings\":[{Rec("V", "B")}]}}"));
        Assert.NotNull(p);
        Assert.True(p!.Ok);
        Assert.Equal(new[] { R(0.9, "T", "A"), R(0.95, "V", "B") }, p.Recordings);
    }

    [Fact] // [EDGE-artist-lookup-48]
    public void Client_Parse_JoinphraseNeedsName()
    {
        string artists = "[{\"joinphrase\":\" feat. \"},{\"name\":\"A\",\"joinphrase\":\" & \"},{\"name\":\"  \",\"joinphrase\":\" x \"},{\"name\":\"B\"}]";
        string onlyJoins = "[{\"joinphrase\":\" & \"},{\"name\":\"\",\"joinphrase\":\" feat. \"}]";
        string trailing = "[{\"name\":\"A\",\"joinphrase\":\" & \"},{\"name\":\" \"}]";
        var p = AcoustIdClient.Parse(Body($"{{\"score\":0.9,\"recordings\":[{{\"title\":\"T\",\"artists\":{artists}}},{{\"title\":\"U\",\"artists\":{onlyJoins}}},{{\"title\":\"V\",\"artists\":{trailing}}}]}}"))!;
        Assert.Equal(new[] { R(0.9, "T", "A & B"), R(0.9, "V", "A") }, p.Recordings);
    }

    [Fact] // [EDGE-artist-lookup-35] [EDGE-artist-lookup-36]
    public async Task Client_Parse()
    {
        var recs = new List<string>();
        for (int i = 0; i < 3; i++) recs.Add($"{{\"title\":\"NoArtist{i}\"}}");
        recs.Add("{\"title\":\"\",\"artists\":[{\"name\":\"X\"}]}");
        for (int i = 0; i < 9; i++) recs.Add($"{{\"title\":\"T{i}\",\"artists\":[{{\"name\":\"A{i}\",\"joinphrase\":\" feat. \"}},{{\"name\":\"B\"}}]}}");
        string json = $"{{\"status\":\"ok\",\"results\":[{{\"score\":0.9,\"recordings\":[{string.Join(",", recs)}]}}]}}";
        var p = AcoustIdClient.Parse(json)!;
        Assert.True(p.Ok);
        Assert.Equal(Enumerable.Range(0, 8).Select(i => $"T{i}"), p.Recordings.Select(r => r.Title));
        Assert.Equal("A0 feat. B", p.Recordings[0].Artist);
        Assert.All(p.Recordings, r => Assert.Equal(0.9, r.Score));
        Assert.Null(AcoustIdClient.Parse("{\"results\":[]}"));
        Assert.Null(AcoustIdClient.Parse("nope"));

        string huge = OkEmpty[..^1] + ",\"pad\":\"" + new string('x', AcoustIdClient.MaxResponseBytes) + "\"}";
        var (client, handler, _) = Client((_, _) => Json(200, huge));
        var r = await client.LookupAsync(10, "fp", CancellationToken.None);
        Assert.Equal((AcoustIdStatus.Rejected, 1), (r.Status, handler.Seen.Count));
        var (client2, handler2, _) = Client((_, _) => Json(503, huge));
        Assert.Equal(AcoustIdStatus.Unreachable, (await client2.LookupAsync(10, "fp", CancellationToken.None)).Status);
        Assert.Equal(3, handler2.Seen.Count);
    }

    // ── The run ──

    private sealed class FakeDeps
    {
        public readonly List<string> Events = [];
        public int Fingerprints, Lookups, FingerprintsAfterCancel;
        public Func<string, int, CancellationToken, Task<AcoustIdResponse>> Answer = (_, _, _) => Task.FromResult(Ok());
        public Func<string, bool> FailFingerprint = _ => false;
        public volatile bool Cancelled;

        public ArtistLookupDeps For(AcoustIdCache cache) => new(
            _ => Log("enter"), () => Log("exit"),
            (p, _) => { Log("hash:" + p); return "h-" + p.ToLowerInvariant(); },
            (p, ct) =>
            {
                bool afterCancel = Cancelled; // set only once the token has fired
                ct.ThrowIfCancellationRequested();
                Log("fp:" + p);
                Interlocked.Increment(ref Fingerprints);
                if (afterCancel) Interlocked.Increment(ref FingerprintsAfterCancel);
                if (FailFingerprint(p)) throw new InvalidDataException("not audio");
                return new Fingerprint(10, p);
            },
            (fp, ct) =>
            {
                int n = Interlocked.Increment(ref Lookups);
                Log("lookup:" + fp.Value);
                return Answer(fp.Value, n, ct);
            },
            cache);

        private void Log(string e) { lock (Events) Events.Add(e); }
    }

    private static AcoustIdResponse Ok(params AcoustIdRecording[] recs) => new(AcoustIdStatus.Ok, recs, null, 200);
    private static AcoustIdResponse Status(AcoustIdStatus s, int? code = null, int http = 400) => new(s, [], code, http);

    private AcoustIdCache NewCache(Func<DateTime>? clock = null, string name = "cache.json") => new(Path.Combine(_dir, name), clock);

    private static List<string> Paths(int n) => Enumerable.Range(0, n).Select(i => $@"C:\mod\s{i}.scd").ToList();

    [Fact] // [AC-artist-lookup-3] [EDGE-artist-lookup-22] [EDGE-artist-lookup-27]
    public async Task Run_CancelStopsPromptly()
    {
        using var cts = new CancellationTokenSource();
        var deps = new FakeDeps();
        deps.Answer = async (_, n, ct) =>
        {
            if (n < 3) return Ok(R(0.9, "Song", "A"));
            cts.Cancel();
            deps.Cancelled = true;
            await Task.Delay(Timeout.Infinite, ct);
            return Ok();
        };
        var cache = NewCache();
        var paths = Paths(20);
        var results = await ArtistLookupRun.RunAsync(paths, deps.For(cache), null, cts.Token);

        Assert.Equal(LookupStop.Cancelled, results.Stop);
        Assert.Equal(3, deps.Lookups);
        Assert.Equal(0, deps.FingerprintsAfterCancel);
        var reread = NewCache();
        Assert.NotNull(reread.TryGet("h-" + paths[1].ToLowerInvariant())); // flushed in the finally
    }

    [Fact] // [EDGE-artist-lookup-19]
    public async Task Run_InvalidKeyWithFullChannel_ReturnsQuickly()
    {
        var deps = new FakeDeps();
        deps.Answer = async (_, _, _) => { await Task.Delay(300); return Status(AcoustIdStatus.InvalidKey, 4); };
        var run = ArtistLookupRun.RunAsync(Paths(50), deps.For(NewCache()), null, CancellationToken.None);
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(30))));
        var results = await run;
        Assert.Equal(LookupStop.InvalidKey, results.Stop);
        Assert.Equal(1, deps.Lookups);
        Assert.True(deps.Fingerprints < 50);
    }

    [Fact] // [EDGE-artist-lookup-43]
    public async Task Run_RefusedStopsRun()
    {
        var deps = new FakeDeps();
        deps.Answer = async (_, _, _) => { await Task.Delay(300); return Status(AcoustIdStatus.Refused, 2); };
        var run = ArtistLookupRun.RunAsync(Paths(50), deps.For(NewCache()), null, CancellationToken.None);
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(30))));
        var results = await run;
        Assert.Equal((LookupStop.Refused, 2, 1), (results.Stop, results.StopCode!.Value, deps.Lookups));
    }

    [Fact] // [EDGE-artist-lookup-20]
    public async Task Run_StopsOnUnreachable()
    {
        var deps = new FakeDeps { Answer = (_, _, _) => Task.FromResult(Status(AcoustIdStatus.Unreachable, http: 503)) };
        var results = await ArtistLookupRun.RunAsync(Paths(20), deps.For(NewCache()), null, CancellationToken.None);
        Assert.Equal(LookupStop.Unreachable, results.Stop);
        Assert.Equal(5, deps.Lookups);
        Assert.True(deps.Fingerprints < 20);

        var mixed = new FakeDeps { Answer = (_, n, _) => Task.FromResult(n == 5 ? Ok() : Status(AcoustIdStatus.Unreachable, http: 503)) };
        var r2 = await ArtistLookupRun.RunAsync(Paths(9), mixed.For(NewCache(name: "c2.json")), null, CancellationToken.None);
        Assert.Equal(LookupStop.None, r2.Stop);
        Assert.Equal(9, mixed.Lookups);
    }

    [Fact] // [EDGE-artist-lookup-42]
    public async Task Run_RejectionsDontCountTowardUnreachable()
    {
        var cache = NewCache();
        var deps = new FakeDeps { Answer = (_, _, _) => Task.FromResult(Status(AcoustIdStatus.Rejected, 3)) };
        var paths = Paths(5);
        var r = await ArtistLookupRun.RunAsync(paths, deps.For(cache), null, CancellationToken.None);
        Assert.Equal(LookupStop.None, r.Stop);
        Assert.Equal(5, r.Failures.Count(f => f.Value == ArtistSkip.LookupFailed));
        Assert.Equal(new Dictionary<string, int> { ["3"] = 5 }, r.RejectedByCode);
        Assert.All(paths, p => Assert.Null(cache.TryGet("h-" + p.ToLowerInvariant()))); // never cached

        // 3 unreachable, 2 rejected, 2 unreachable: the rejections didn't reset the streak
        var seq = new[] { 'U', 'U', 'U', 'R', 'R', 'U', 'U', 'U', 'U' };
        var d2 = new FakeDeps
        {
            Answer = (_, n, _) => Task.FromResult(seq[n - 1] == 'U' ? Status(AcoustIdStatus.Unreachable, http: 503) : Status(AcoustIdStatus.Rejected, null, 404)),
        };
        var r2 = await ArtistLookupRun.RunAsync(Paths(9), d2.For(NewCache(name: "c2.json")), null, CancellationToken.None);
        Assert.Equal(LookupStop.Unreachable, r2.Stop);
        Assert.Equal(7, d2.Lookups);
        Assert.Equal(new Dictionary<string, int> { ["http 404"] = 2 }, r2.RejectedByCode);
        Assert.Equal("http 404×2", r2.RejectedText);
    }

    [Fact] // [AC-artist-lookup-3]
    public async Task Run_GateHeldPerSong()
    {
        var deps = new FakeDeps { FailFingerprint = p => p.EndsWith("s1.scd") };
        var r = await ArtistLookupRun.RunAsync(Paths(3), deps.For(NewCache()), null, CancellationToken.None);
        var stage1 = deps.Events.Where(e => !e.StartsWith("lookup:")).ToList();
        Assert.Equal(new[]
        {
            "enter", @"hash:C:\mod\s0.scd", @"fp:C:\mod\s0.scd", "exit",
            "enter", @"hash:C:\mod\s1.scd", @"fp:C:\mod\s1.scd", "exit", // exit after a failure too
            "enter", @"hash:C:\mod\s2.scd", @"fp:C:\mod\s2.scd", "exit",
        }, stage1);
        Assert.Equal(ArtistSkip.FingerprintFailed, r.Failures[@"C:\mod\s1.scd"]);
        Assert.Equal(2, deps.Lookups);
    }

    [Fact] // [EDGE-artist-lookup-10]
    public async Task Run_DedupesByPath()
    {
        var deps = new FakeDeps();
        var r = await ArtistLookupRun.RunAsync([@"C:\mod\a.scd", @"C:\MOD\A.scd", @"C:\mod\b.scd"], deps.For(NewCache()), null, CancellationToken.None);
        Assert.Equal((2, 2), (deps.Fingerprints, deps.Lookups));
        Assert.Equal(2, r.Recordings.Count);
    }

    [Fact] // [AC-artist-lookup-8] [EDGE-artist-lookup-25]
    public async Task Run_CacheHitSkipsFingerprintAndRequest()
    {
        var day0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var cache = NewCache(() => day0);
        cache.Set(@"h-c:\mod\hit.scd", [R(0.9, "Song", "A")]);
        cache.Set(@"h-c:\mod\empty.scd", []);
        cache.Flush();

        var deps = new FakeDeps();
        var r = await ArtistLookupRun.RunAsync([@"C:\mod\hit.scd", @"C:\mod\empty.scd"], deps.For(NewCache(() => day0.AddDays(10))), null, CancellationToken.None);
        Assert.Equal((0, 0, 2), (deps.Fingerprints, deps.Lookups, r.CacheHits));
        Assert.Empty(r.Recordings[@"C:\mod\empty.scd"]);

        // an empty answer older than 30 days is asked again; a real one never expires
        var later = new FakeDeps();
        var r2 = await ArtistLookupRun.RunAsync([@"C:\mod\hit.scd", @"C:\mod\empty.scd"], later.For(NewCache(() => day0.AddDays(31))), null, CancellationToken.None);
        Assert.Equal((1, 1, 1), (later.Fingerprints, later.Lookups, r2.CacheHits));

        // a code-18 NotFound is cached as an empty answer
        var nf = new FakeDeps { Answer = (_, _, _) => Task.FromResult(Status(AcoustIdStatus.NotFound, 18)) };
        var c3 = NewCache(name: "c3.json");
        await ArtistLookupRun.RunAsync([@"C:\mod\nf.scd"], nf.For(c3), null, CancellationToken.None);
        Assert.Empty(NewCache(name: "c3.json").TryGet(@"h-c:\mod\nf.scd")!);
    }

    // ── Cache ──

    [Fact] // [AC-artist-lookup-8] [EDGE-artist-lookup-27]
    public void Cache_ThrottledFlush()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var cache = NewCache(() => now);
        for (int i = 0; i < 50; i++)
        {
            cache.Set("h" + i, [R(0.91, "Tïtle " + i, "Artist \"" + i + "\"")]);
            cache.FlushIfDue();
            now += TimeSpan.FromMilliseconds(150);
        }
        Assert.Equal(1, cache.FileWrites); // 7.5 s of writes
        cache.Flush();
        Assert.Equal(2, cache.FileWrites);
        cache.Flush();
        Assert.Equal(2, cache.FileWrites); // nothing new
        cache.Set("late", []);
        now += AcoustIdCache.FlushEvery;
        cache.FlushIfDue();
        Assert.Equal(3, cache.FileWrites);

        var reread = NewCache(() => now);
        Assert.Equal(R(0.91, "Tïtle 7", "Artist \"7\""), reread.TryGet("h7")!.Single());
        Assert.Empty(reread.TryGet("late")!);
        Assert.False(File.Exists(Path.Combine(_dir, "cache.json.tmp")));
    }

    [Fact] // [EDGE-artist-lookup-49]
    public void Cache_FutureDatedEmptyEntryExpires()
    {
        var day = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var tomorrow = NewCache(() => day.AddDays(1));
        tomorrow.Set("empty", []);
        tomorrow.Set("full", [R(0.9, "S", "A")]);
        tomorrow.Flush();
        var today = NewCache(() => day);
        Assert.Null(today.TryGet("empty"));
        Assert.Single(today.TryGet("full")!);
        var same = NewCache(() => day, "same.json");
        same.Set("empty", []);
        Assert.Empty(same.TryGet("empty")!);
    }

    [Fact] // [EDGE-artist-lookup-50] a non-finite score in the file drops that entry only
    public void Cache_NonFiniteScoreInFileDropped()
    {
        string path = Path.Combine(_dir, "cache.json");
        File.WriteAllText(path, "{\"version\":1,\"songs\":{\"bad\":{\"at\":\"2026-12-16\",\"recs\":[{\"s\":1e400,\"t\":\"T\",\"a\":\"A\"}]},"
            + "\"good\":{\"at\":\"2026-12-16\",\"recs\":[{\"s\":0.9,\"t\":\"U\",\"a\":\"B\"}]}}}");
        var cache = NewCache();
        Assert.Null(cache.TryGet("bad"));
        Assert.Equal(R(0.9, "U", "B"), cache.TryGet("good")!.Single());
    }

    [Fact] // [EDGE-artist-lookup-50]
    public void Cache_FlushSerializationErrorLogged()
    {
        string path = Path.Combine(_dir, "nan.json");
        var cache = new AcoustIdCache(path);
        cache.Set("h", [new AcoustIdRecording(double.NaN, "T", "A")]);
        cache.Flush();
        Assert.Equal(0, cache.FileWrites);
        Assert.False(File.Exists(path));
        cache.Set("h", [R(0.9, "T", "A")]);
        cache.Flush();
        Assert.Equal(1, cache.FileWrites);
        Assert.True(File.Exists(path));
    }

    [Fact] // [EDGE-artist-lookup-27]
    public void Cache_ConcurrentReadWrite()
    {
        var cache = NewCache();
        Parallel.For(0, 2, t =>
        {
            for (int i = 0; i < 500; i++)
            {
                cache.Set($"t{t}-{i}", [R(0.9, "S", "A")]);
                cache.TryGet($"t{1 - t}-{i}");
                cache.FlushIfDue();
            }
        });
        cache.Flush();
        var reread = NewCache();
        for (int t = 0; t < 2; t++)
            for (int i = 0; i < 500; i++)
                Assert.NotNull(reread.TryGet($"t{t}-{i}"));
    }

    [Fact] // [EDGE-artist-lookup-26]
    public void Cache_CorruptSetAside()
    {
        string path = Path.Combine(_dir, "cache.json");
        File.WriteAllText(path, "not json");
        var cache = NewCache();
        Assert.Null(cache.TryGet("x"));
        Assert.True(File.Exists(path + ".bad"));

        File.WriteAllText(path, "{\"version\":2,\"songs\":{}}");
        Assert.Null(NewCache().TryGet("x"));
        Assert.True(File.Exists(path + ".v2.bak"));
        cache.Set("y", []);
        cache.Flush();
        Assert.NotNull(NewCache().TryGet("y"));
    }

    [Fact] // [EDGE-artist-lookup-26]
    public void Cache_UnwritableOrUnreadable_RunGoesOn()
    {
        // the cache path is a folder: the write fails, logged, nothing thrown
        string folder = Path.Combine(_dir, "isdir.json");
        Directory.CreateDirectory(folder);
        var cache = new AcoustIdCache(folder);
        cache.Set("a", []);
        cache.Flush();
        Assert.True(Directory.Exists(folder));

        // a file that can't be read now is never overwritten later
        string path = Path.Combine(_dir, "locked.json");
        File.WriteAllText(path, "{\"version\":1,\"songs\":{}}");
        string original = File.ReadAllText(path);
        AcoustIdCache locked;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            locked = new AcoustIdCache(path);
            Assert.Null(locked.TryGet("x"));
        }
        locked.Set("x", [R(0.9, "S", "A")]);
        locked.Flush();
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(0, locked.FileWrites);
    }

    [Fact] // [AC-artist-lookup-8]
    public void WaveformStore_HashOf_UsesCache()
    {
        var store = new WaveformStore(Path.Combine(_dir, "wf"));
        string song = Path.Combine(_dir, "song.scd");
        File.WriteAllBytes(song, Encoding.UTF8.GetBytes("song bytes"));
        string h = store.HashOf(song, CancellationToken.None);
        Assert.Equal(WaveformStore.Sha256Hex(File.ReadAllBytes(song)), h);
        int before = store.HashComputations;
        Assert.Equal(h, store.HashOf(song, CancellationToken.None));
        Assert.Equal(before, store.HashComputations);
        Assert.Throws<FileNotFoundException>(() => store.HashOf(Path.Combine(_dir, "missing.scd"), CancellationToken.None));
    }

    // ── Key ──

    [Fact] // [AC-artist-lookup-9] [EDGE-artist-lookup-17]
    public void Key_FromMetadata()
    {
        Assert.Null(AcoustIdKey.From([]));
        Assert.Null(AcoustIdKey.From([new AssemblyMetadataAttribute("AcoustIdKey", "")]));
        Assert.Null(AcoustIdKey.From([new AssemblyMetadataAttribute("AcoustIdKey", "   ")]));
        Assert.Null(AcoustIdKey.From([new AssemblyMetadataAttribute("Other", "abc")]));
        Assert.Equal("abc", AcoustIdKey.From([new AssemblyMetadataAttribute("AcoustIdKey", " abc ")]));
    }

    // ── Plan and text ──

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoNames = new Dictionary<string, IReadOnlyList<string>>();

    private static (TagRenamePlan Plan, Dictionary<ArtistSkip, int> Skipped) Build(IEnumerable<StatsEntry> entries,
        Func<string, IReadOnlyList<AcoustIdRecording>?> recs, IReadOnlyDictionary<string, IReadOnlyList<string>>? names = null) =>
        ArtistLookupPlan.Build(entries.Select(e => (e, ArtistMatch.TitleOf(e.Name)!)).ToList(), recs, _ => null, names ?? NoNames, rel => rel);

    [Fact] // [AC-artist-lookup-7] [EDGE-artist-lookup-11] [EDGE-artist-lookup-31]
    public void Build_NamesKeepStatsAndTitle()
    {
        var names = new Dictionary<string, IReadOnlyList<string>> { ["Pop"] = ["Other - Artist (100 BPM)", "Other"] };
        var (plan, skipped) = Build(
            [E("My Song (120 BPM) [8A Am] (00:03:20)", "a.scd"), E("My  Song [E5] Live", "b.scd"), E("Other", "c.scd")],
            rel => [R(0.9, rel switch { "a.scd" => "My Song", "b.scd" => "My Song Live", _ => "Other" }, "Artist")], names);

        Assert.Equal(new[] { "My Song - Artist (120 BPM) [8A Am] (00:03:20)", "My Song Live - Artist [E5]" }, plan.Order.Select(o => o.NewName));
        Assert.Equal(1, plan.NameTaken);
        Assert.Empty(skipped);
        Assert.Equal(new[] { "a.scd", "b.scd", "c.scd" }, plan.ToWrite.Select(w => w.Rel)); // NameTaken still written
        Assert.All(plan.ToWrite, w => Assert.Equal(("Artist", "", ""), (w.Embed.Artist, w.Embed.Title, w.Embed.Album)));
    }

    [Fact] // [EDGE-artist-lookup-29] [EDGE-artist-lookup-41]
    public void Build_ArtistCleaned()
    {
        string longArtist = new('a', 130);
        var artists = new Dictionary<string, string> { ["a.scd"] = "A - B", ["b.scd"] = "\u202EEvil", ["c.scd"] = longArtist, ["d.scd"] = "\u200B\u202E" };
        var (plan, skipped) = Build([E("Alpha", "a.scd"), E("Beta", "b.scd"), E("Gamma", "c.scd"), E("Delta", "d.scd")],
            rel => [R(0.9, rel switch { "a.scd" => "Alpha", "b.scd" => "Beta", "c.scd" => "Gamma", _ => "Delta" }, artists[rel])]);

        Assert.Equal("Alpha - A – B", plan.Order[0].NewName);
        Assert.Equal("Beta - Evil", plan.Order[1].NewName);
        Assert.Equal(120, OptionStatsNaming.BaseName(plan.Order[2].NewName).Length - "Gamma - ".Length);
        Assert.EndsWith("…", plan.Order[2].NewName);
        Assert.Equal(3, plan.Order.Count);
        Assert.Equal(1, skipped[ArtistSkip.UnusableArtist]);
        Assert.DoesNotContain(plan.ToWrite, w => w.Rel == "d.scd");
        Assert.Equal("", SongTagNaming.ArtistPart("Unknown"));
        Assert.Equal("", SongTagNaming.ArtistPart("[unknown]"));
    }

    [Fact] // [EDGE-artist-lookup-10]
    public void Build_SameFileManyPlaylists()
    {
        var (plan, _) = Build([E("Song", "a.scd", "Pop"), E("Song", "a.scd", "Rock")], _ => [R(0.9, "Song", "A")]);
        Assert.Equal(2, plan.Order.Count);
        Assert.Single(plan.ToWrite);

        // two titles for one file that match different artists: renamed each, but no write
        var (split, _) = Build([E("Alpha", "x.scd", "Pop"), E("Beta", "x.scd", "Rock")], _ => [R(0.9, "Alpha", "X"), R(0.9, "Beta", "Y")]);
        Assert.Equal(new[] { "Alpha - X", "Beta - Y" }, split.Order.Select(o => o.NewName));
        Assert.Empty(split.ToWrite);
    }

    [Fact] // [EDGE-artist-lookup-11] two files in one playlist whose new names collide
    public void Build_TwoFilesSameNewName()
    {
        var (plan, _) = Build([E("Song (120 BPM)", "a.scd"), E("Song (100 BPM)", "b.scd")], _ => [R(0.9, "Song", "A")]);
        Assert.Equal(new[] { "Song - A (120 BPM)" }, plan.Order.Select(o => o.NewName));
        Assert.Equal(1, plan.NameTaken);
        Assert.Equal(2, plan.ToWrite.Count);
    }

    [Fact] // [AC-artist-lookup-5] failures and unanswered songs are counted
    public void Build_FailuresCounted()
    {
        var failures = new Dictionary<string, ArtistSkip> { ["f.scd"] = ArtistSkip.FingerprintFailed };
        var (plan, skipped) = ArtistLookupPlan.Build([(E("Alpha", "f.scd"), "Alpha"), (E("Beta", "n.scd"), "Beta")], _ => null,
            rel => failures.TryGetValue(rel, out var f) ? f : null, NoNames, rel => rel);
        Assert.Empty(plan.Order);
        Assert.Equal(1, skipped[ArtistSkip.FingerprintFailed]);
        Assert.Equal(1, skipped[ArtistSkip.LookupFailed]);
    }

    private static TagRenamePlan PlanOf(int count) =>
        new(new Dictionary<StatsEntry, string>(), Enumerable.Range(0, count).Select(i => (E($"Song {i}", $"{i}.scd"), $"Song {i} - A")).ToList(),
            count + 3, 0, 0, 2, []);

    [Fact] // [AC-artist-lookup-6] [EDGE-artist-lookup-37]
    public void ConfirmText_CountsExamplesWarnings()
    {
        var skipped = new Dictionary<ArtistSkip, int> { [ArtistSkip.NotFound] = 4, [ArtistSkip.Mashup] = 0 };
        string text = ArtistLookupText.Confirm(PlanOf(7), skipped, 12, @"E:\backups\run", En);
        var lines = text.Split('\n');
        Assert.Equal(string.Format(En("ArtistLookup_Confirm"), 7, 12), lines[0]);
        Assert.Equal(TagRenameText.MaxExamples, lines.Count(l => l.Contains(" → ")));
        Assert.Contains(string.Format(En("ArtistLookup_Skip_NotFound"), 4), lines);
        Assert.DoesNotContain(lines, l => l == string.Format(En("ArtistLookup_Skip_Mashup"), 0));
        Assert.Contains(string.Format(En("RenameFromTags_NameTaken"), 2), lines);
        Assert.Contains(En("RenameFromTags_QueuesWarning"), lines);
        Assert.Contains(string.Format(En("ArtistLookup_FilesWarning"), @"E:\backups\run"), lines);

        string nothing = ArtistLookupText.NothingToLookUp(new Dictionary<ArtistSkip, int> { [ArtistSkip.Mashup] = 3, [ArtistSkip.NoUsableTitle] = 0 }, En);
        Assert.Equal(En("ArtistLookup_NothingToLookUp") + "\n" + string.Format(En("ArtistLookup_Skip_Mashup"), 3), nothing);
        Assert.Equal(En("ArtistLookup_NothingToLookUp"), ArtistLookupText.NothingToLookUp(new Dictionary<ArtistSkip, int>(), En));

        string none = ArtistLookupText.Skips(skipped, En);
        Assert.StartsWith(En("ArtistLookup_NoMatches"), none);
        Assert.Contains(string.Format(En("ArtistLookup_Skip_NotFound"), 4), none);
    }

    [Fact] // [AC-artist-lookup-7]
    public void SummaryText_EachLineOnce()
    {
        var skipped = Enum.GetValues<ArtistSkip>().Where(s => s != ArtistSkip.NameTaken).ToDictionary(s => s, s => (int)s + 1);
        var r = new TagRenameResult(5, 7, 0, 0, 2, 1, true, 3, 1, 1, 1, 1, @"E:\backups\run", ["Pop: locked"], true);
        string text = ArtistLookupText.Summary(skipped, r, @"E:\backups\run.renames.txt", En);
        var lines = text.Split('\n').Where(l => l.Length > 0).ToList();
        Assert.Equal(lines.Count, lines.Distinct().Count());
        Assert.DoesNotContain("tag name", text);
        Assert.DoesNotContain(En("RenameFromTags_NoTitle").Split('}')[1].Trim(), text);
        Assert.DoesNotContain(En("RenameFromTags_Unchanged").Split('}')[1].Trim(), text);
        Assert.Equal(string.Format(En("ArtistLookup_Renamed"), 5, 7), lines[0]);
        Assert.Contains(string.Format(En("ArtistLookup_RenameList"), @"E:\backups\run.renames.txt"), lines);
        Assert.Contains(string.Format(En("RenameFromTags_Backups"), @"E:\backups\run"), lines);
        foreach (var s in skipped.Keys) Assert.Contains(string.Format(En("ArtistLookup_Skip_" + s), (int)s + 1), lines);

        // Rename from tags' own summary is unchanged by the shared tail
        var tr = new TagRenameResult(5, 7, 1, 1, 2, 1, true, 3, 1, 1, 1, 1, @"E:\backups\run", ["Pop: locked"], true);
        string own = TagRenameText.Summary(tr, En);
        Assert.Equal(string.Format(En("RenameFromTags_Renamed"), 5, 7), own.Split('\n')[0]);
        Assert.Contains(En("RenameFromTags_Restore"), own);
        Assert.EndsWith("Pop: locked", own);
    }

    [Fact] // [AC-artist-lookup-7] [EDGE-artist-lookup-24] [EDGE-artist-lookup-40]
    public void RenameList_FromSavedChangesOnly()
    {
        var pop = new Playlist { Name = "Pop" };
        var rock = new Playlist { Name = "Rock" };
        string text = ArtistLookupText.RenameList([new(pop, new Option(), "Alpha", "Alpha - X"), new(rock, new Option(), "Beta (100 BPM)", "Beta - Y (100 BPM)")]);
        Assert.Equal("Pop: Alpha → Alpha - X\nRock: Beta (100 BPM) → Beta - Y (100 BPM)\n", text);
    }
}

/// <summary>The bundled fpcalc on real SCDs.</summary>
[Collection("ffmpeg")]
public sealed class ArtistLookupFpcalcTests : IDisposable
{
    private readonly AdpcmScdFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private static void SkipWithoutFpcalc() => Skip.IfNot(Fpcalc.Available, "fpcalc.exe not in the test output");

    [SkippableFact] // [EDGE-artist-lookup-13] [EDGE-artist-lookup-15]
    public void Fpcalc_ParseAndFailures()
    {
        Assert.Equal(new Fingerprint(14, "AQ"), Fpcalc.Parse("{\"duration\": 14.5, \"fingerprint\": \"AQ\"}"));
        Assert.Equal(new Fingerprint(16, "AQ"), Fpcalc.Parse("{\"duration\": 15.5, \"fingerprint\": \"AQ\"}"));
        Assert.Null(Fpcalc.Parse("{\"duration\": 15}"));
        Assert.Null(Fpcalc.Parse("{\"duration\": 0, \"fingerprint\": \"AQ\"}"));
        Assert.Null(Fpcalc.Parse("not json"));

        SkipWithoutFpcalc();
        string text = _fx.PathFor("notes.txt");
        File.WriteAllText(text, "not audio at all");
        Assert.ThrowsAny<Exception>(() => Fpcalc.Run(text, CancellationToken.None));

        string ogg = TaggedScd.Ogg(_fx, "slow", "", 15);
        Assert.Throws<TimeoutException>(() => Fpcalc.Run(ogg, CancellationToken.None, TimeSpan.FromMilliseconds(1)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => Fpcalc.Run(ogg, cts.Token));
    }

    [SkippableFact] // [EDGE-artist-lookup-15] a timeout or a cancel mid-run leaves no temp Ogg behind
    public void Fpcalc_TimeoutAndCancel_NoTempLeft()
    {
        SkipWithoutFpcalc();
        string scd = TaggedScd.Wrap(_fx, TaggedScd.Ogg(_fx, "long", "", 120), "long"); // fpcalc takes ~130 ms on this
        var before = Directory.GetFiles(Path.GetTempPath(), "pickles-ogg-*").ToHashSet();

        Assert.Throws<TimeoutException>(() => ScdOggExtractor.WithExtractedOgg(scd, ogg => Fpcalc.Run(ogg, CancellationToken.None, TimeSpan.FromMilliseconds(1))));
        using (var cts = new CancellationTokenSource())
            Assert.ThrowsAny<OperationCanceledException>(() => ScdOggExtractor.WithExtractedOgg(scd, ogg =>
            {
                cts.CancelAfter(30); // armed once the Ogg exists, so it fires while fpcalc runs
                return Fpcalc.Run(ogg, cts.Token);
            }));

        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "pickles-ogg-*").Where(f => !before.Contains(f)));
    }

    [SkippableFact] // [EDGE-artist-lookup-14]
    public void Fpcalc_RealOnScdFixture()
    {
        SkipWithoutFpcalc();
        var before = Directory.GetFiles(Path.GetTempPath(), "pickles-ogg-*").ToHashSet();

        string vorbis = TaggedScd.Wrap(_fx, TaggedScd.Ogg(_fx, "fp", "", 15), "fp");
        var fp = Fpcalc.OfScd(vorbis, CancellationToken.None);
        Assert.NotEmpty(fp.Value);
        Assert.InRange(fp.Duration, 14, 16);

        var adpcm = Fpcalc.OfScd(_fx.MakeAdpcmScd(), CancellationToken.None);
        Assert.NotEmpty(adpcm.Value);
        Assert.InRange(adpcm.Duration, 2, 4);

        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "pickles-ogg-*").Where(f => !before.Contains(f)));
    }
}
