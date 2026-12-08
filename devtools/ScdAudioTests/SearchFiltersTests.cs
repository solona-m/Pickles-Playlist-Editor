using Pickles_Playlist_Editor;
using Pickles_Playlist_Editor.Utils;
using Windows.System;
using Xunit;

namespace ScdAudioTests;

public class SearchFiltersTests
{
    private static SearchFilterState Bpm(int min, int max, bool hd = false)
    {
        var s = new SearchFilterState();
        s.SetBpmMin(min);
        s.SetBpmMax(max);
        s.HalfDoubleTime = hd;
        return s;
    }

    [Fact] // [AC-bpm-key-search-filters-2]
    public void Bpm_InclusiveRange()
    {
        var s = Bpm(100, 120);
        Assert.True(s.Passes("x", 100, null));
        Assert.True(s.Passes("x", 120, null));
        Assert.False(s.Passes("x", 99, null));
        Assert.False(s.Passes("x", 121, null));
    }

    [Fact] // [AC-bpm-key-search-filters-2]
    public void HalfDouble_MatchesDoubledAndHalved()
    {
        var s = Bpm(120, 130, hd: true);
        Assert.True(s.Passes("x", 62, null));
        Assert.True(s.Passes("x", 250, null));
        Assert.False(s.Passes("x", 90, null));
        s.HalfDoubleTime = false;
        Assert.False(s.Passes("x", 62, null));
    }

    [Fact] // [AC-bpm-key-search-filters-2] [EDGE-bpm-key-search-filters-3]
    public void FullRange_IsOff()
    {
        var s = new SearchFilterState();
        Assert.False(s.IsActive);
        s.SetBpmMin(40);
        s.SetBpmMax(170);
        Assert.False(s.BpmActive);
        Assert.False(s.IsActive);
        Assert.True(s.Passes("x", 300, null));
        Assert.True(s.Passes("x", null, null));
        s.HalfDoubleTime = true;
        Assert.False(s.IsActive);
    }

    [Fact] // [EDGE-bpm-key-search-filters-1]
    public void SetBpm_ClampsAcrossBounds()
    {
        var s = new SearchFilterState();
        s.SetBpmMax(110);
        s.SetBpmMin(150);
        Assert.Equal(110, s.BpmMin);

        s = new SearchFilterState();
        s.SetBpmMin(120);
        s.SetBpmMax(90);
        Assert.Equal(120, s.BpmMax);
        Assert.True(s.Passes("x", 120, null));
        Assert.False(s.Passes("x", 119, null));
        Assert.False(s.Passes("x", 121, null));
    }

    [Fact] // [EDGE-bpm-key-search-filters-2]
    public void SetBpm_ClampsToFloorCeiling()
    {
        var s = new SearchFilterState();
        s.SetBpmMin(10);
        Assert.Equal(40, s.BpmMin);
        s.SetBpmMax(500);
        Assert.Equal(170, s.BpmMax);
    }

    [Fact] // [EDGE-bpm-key-search-filters-4]
    public void ZeroBpm_EmptyOrGarbageKey_AreUnanalysed()
    {
        var s = Bpm(100, 120);
        Assert.False(s.Passes("x", 0, null));
        s.IncludeUnanalysed = true;
        Assert.True(s.Passes("x", 0, null));

        var k = new SearchFilterState();
        k.PickKey("8A");
        Assert.False(k.Passes("x", null, ""));
        Assert.False(k.Passes("x", null, "H#zz"));
        k.IncludeUnanalysed = true;
        Assert.True(k.Passes("x", null, ""));
        Assert.True(k.Passes("x", null, "H#zz"));
    }

    [Fact] // [EDGE-bpm-key-search-filters-5]
    public void HalfDouble_RealHalvesAndInclusiveBounds()
    {
        Assert.True(Bpm(42, 43, hd: true).Passes("x", 85, null));
        var s = Bpm(120, 130, hd: true);
        Assert.True(s.Passes("x", 65, null));
        Assert.False(s.Passes("x", 66, null));
    }

    [Fact] // [AC-bpm-key-search-filters-3]
    public void PickKey_SelectsCompatibleSet()
    {
        var s = new SearchFilterState();
        Assert.True(s.PickKey("8A"));
        Assert.Equal("8A", s.PickedKey);
        Assert.Equal(new[] { "7A", "8A", "8B", "9A" }, s.Keys.OrderBy(k => k));
        foreach (var key in new[] { "Am", "Em", "Dm", "C", "A Minor" })
            Assert.True(s.Passes("x", null, key), key);
        Assert.False(s.Passes("x", null, "D"));
        Assert.False(s.Passes("x", null, "F#m"));
        foreach (var bad in new[] { "13A", "8C", "", null! })
            Assert.False(s.PickKey(bad));
        Assert.Equal("8A", s.PickedKey);
    }

    [Fact] // [AC-bpm-key-search-filters-4] [EDGE-bpm-key-search-filters-38]
    public void PickKey_SameKeyClears()
    {
        var s = new SearchFilterState();
        s.PickKey("8A");
        Assert.False(s.PickKey("8A"));
        Assert.Null(s.PickedKey);
        Assert.Empty(s.Keys);
        Assert.False(s.KeyActive);
        Assert.DoesNotContain(s.Chips(), c => c.Kind == FilterChipKind.Key);
        Assert.True(s.PickKey("8a"));
        Assert.Equal("8A", s.PickedKey);
    }

    [Fact] // [AC-bpm-key-search-filters-4] [EDGE-bpm-key-search-filters-12]
    public void PickKey_OtherSegmentRepicks()
    {
        var s = new SearchFilterState();
        s.PickKey("8A");
        Assert.True(s.PickKey("9A"));
        Assert.Equal("9A", s.PickedKey);
        Assert.Equal(new[] { "10A", "8A", "9A", "9B" }, s.Keys.OrderBy(k => k));
        s.PickKey("3B");
        Assert.Equal(Camelot.Compatible("3B").OrderBy(k => k), s.Keys.OrderBy(k => k));
    }

    [Fact] // [AC-bpm-key-search-filters-3]
    public void ClearKeys_EmptiesSelection()
    {
        var s = new SearchFilterState();
        s.PickKey("5B");
        s.ClearKeys();
        Assert.Null(s.PickedKey);
        Assert.False(s.KeyActive);
        Assert.Empty(s.Keys);
    }

    [Fact] // [AC-bpm-key-search-filters-3] [EDGE-bpm-key-search-filters-11]
    public void Compatible_Table()
    {
        Assert.Equal(new[] { "8A", "7A", "9A", "8B" }, Camelot.Compatible("8A"));
        Assert.Equal(new[] { "1A", "12A", "2A", "1B" }, Camelot.Compatible("1A"));
        Assert.Equal(new[] { "12B", "11B", "1B", "12A" }, Camelot.Compatible("12B"));
        foreach (var code in Camelot.AllCodes)
        {
            var c = Camelot.Compatible(code);
            Assert.Equal(4, c.Distinct().Count());
            Assert.Equal(code, c[0]);
            Assert.All(c, x => Assert.True(Camelot.TryParseCode(x, out _, out _)));
        }
        Assert.Equal(24, Camelot.AllCodes.Select(c => string.Join(",", Camelot.Compatible(c).OrderBy(x => x))).Distinct().Count());
    }


    [Fact] // [AC-bpm-key-search-filters-5] [EDGE-bpm-key-search-filters-6]
    public void Unanalysed_HiddenUnlessIncluded()
    {
        var s = Bpm(100, 120);
        Assert.False(s.Passes("x", null, "Am"));
        s.IncludeUnanalysed = true;
        Assert.True(s.Passes("x", null, "Am"));

        var both = Bpm(100, 120);
        both.PickKey("8A");
        Assert.False(both.Passes("x", 110, null));
        both.IncludeUnanalysed = true;
        Assert.True(both.Passes("x", 110, null));

        var only = new SearchFilterState { IncludeUnanalysed = true };
        Assert.False(only.IsActive);
        Assert.Empty(only.Chips());
    }

    [Fact] // [EDGE-bpm-key-search-filters-7]
    public void OffPlaceholder_HiddenWhileActive()
    {
        var s = Bpm(100, 130);
        s.IncludeUnanalysed = true;
        Assert.False(s.Passes("Off", 120, "Am"));
        Assert.True(new SearchFilterState().Passes("Off", 120, "Am"));
    }

    [Fact] // [EDGE-bpm-key-search-filters-30]
    public void NullInputs_AreUnanalysed()
    {
        var s = new SearchFilterState();
        s.PickKey("8A");
        Assert.False(s.Passes("x", null, null));
        s.IncludeUnanalysed = true;
        Assert.True(s.Passes("x", null, null));
    }

    [Fact] // [AC-bpm-key-search-filters-6]
    public void Reset_RestoresDefaults()
    {
        var s = Bpm(90, 100, hd: true);
        s.IncludeUnanalysed = true;
        s.PickKey("4B");
        s.Reset();
        Assert.Equal(40, s.BpmMin);
        Assert.Equal(170, s.BpmMax);
        Assert.False(s.HalfDoubleTime);
        Assert.False(s.IncludeUnanalysed);
        Assert.Empty(s.Keys);
        Assert.Null(s.PickedKey);
        Assert.False(s.IsActive);
    }

    [Fact] // [AC-bpm-key-search-filters-7] [EDGE-bpm-key-search-filters-17]
    public void Chips_BpmThenSinglePickedKey()
    {
        var s = Bpm(90, 100, hd: true);
        s.PickKey("8A");
        Assert.Equal(new[] { new FilterChip(FilterChipKind.Bpm, null), new FilterChip(FilterChipKind.Key, "8A") }, s.Chips());

        s.Remove(new FilterChip(FilterChipKind.Key, "8A"));
        Assert.Null(s.PickedKey);
        Assert.True(s.BpmActive);
        s.PickKey("8A");
        s.Remove(s.Chips()[0]);
        Assert.False(s.BpmActive);
        Assert.True(s.HalfDoubleTime);
        s.Remove(s.Chips()[0]);
        Assert.False(s.IsActive);
        Assert.Empty(s.Chips());
    }

    [Fact] // [AC-bpm-key-search-filters-3]
    public void Camelot_CodeKeyNameRoundTrip()
    {
        Assert.Equal(24, Camelot.AllCodes.Distinct().Count());
        Assert.Equal(new[] { "1A", "1B", "2A" }, Camelot.AllCodes.Take(3));
        Assert.Equal("12B", Camelot.AllCodes[^1]);
        foreach (var code in Camelot.AllCodes)
            Assert.Equal(code, Camelot.Code(Camelot.KeyName(code)));
        Assert.Equal("Am", Camelot.KeyName("8A"));
        Assert.Equal("C", Camelot.KeyName("8B"));
        Assert.Equal("F#m", Camelot.KeyName("11A"));
        foreach (var bad in new[] { "0A", "13B", "8C", "", "A", "-1A", "+1A" })
            Assert.False(Camelot.TryParseCode(bad, out _, out _));
        Assert.Empty(Camelot.Compatible("13A"));
        Assert.Null(Camelot.KeyName("8C"));
        Assert.Null(Camelot.Background(0, false));
        Assert.Null(Camelot.Background(13, true));

        var s = new SearchFilterState();
        s.PickKey(" 8a ");
        Assert.Equal("8A", s.PickedKey);
        Assert.True(s.Passes("x", null, "Am"));
    }

    [Fact] // [AC-bpm-key-search-filters-3]
    public void Camelot_BackgroundByCode_MatchesKeyColour()
    {
        foreach (var code in Camelot.AllCodes)
        {
            Assert.True(Camelot.TryParseCode(code, out int n, out bool minor));
            Assert.Equal(Camelot.Background(Camelot.KeyName(code)), Camelot.Background(n, minor));
        }
        // 8B: hue (180 - 240 + 360) % 360 = 300, s 0.85, l 0.70
        var c = Camelot.Background(8, false)!.Value;
        Assert.Equal((byte)244, c.R);
        Assert.Equal((byte)113, c.G);
        Assert.Equal((byte)244, c.B);
    }

    private static (double X, double Y) At(double degrees, double radius)
    {
        double c = CamelotWheelGeometry.Size / 2, rad = degrees * Math.PI / 180;
        return (c + radius * Math.Sin(rad), c - radius * Math.Cos(rad));
    }

    private static string? Hit(double degrees, double fractionOfR)
    {
        double size = CamelotWheelGeometry.Size;
        var (x, y) = At(degrees, fractionOfR * size / 2);
        return CamelotWheelGeometry.HitTest(x, y, size);
    }

    [Fact] // [AC-bpm-key-search-filters-3] [EDGE-bpm-key-search-filters-13]
    public void Wheel_HitTest()
    {
        Assert.Equal("12B", Hit(0, 0.85));
        Assert.Equal("12A", Hit(0, 0.5));
        Assert.Equal("3B", Hit(90, 0.85));
        Assert.Equal("6A", Hit(180, 0.5));
        Assert.Null(Hit(0, 0.1));
        Assert.Null(Hit(0, 1.05));
        Assert.Null(CamelotWheelGeometry.HitTest(0, 0, CamelotWheelGeometry.Size));
        Assert.Equal("12B", Hit(14.99, 0.85));
        Assert.Equal("1B", Hit(15.01, 0.85));
        Assert.Equal("12B", Hit(345.01, 0.85));
        Assert.Equal("11B", Hit(344.99, 0.85));
        Assert.Equal("12A", Hit(0, CamelotWheelGeometry.MidFraction - 0.001));
        Assert.Equal("12B", Hit(0, CamelotWheelGeometry.MidFraction + 0.001));
    }

    [Fact] // [AC-bpm-key-search-filters-3]
    public void Wheel_CenterAnglesAndSegments()
    {
        Assert.Equal(0, CamelotWheelGeometry.CenterAngle(12));
        Assert.Equal(90, CamelotWheelGeometry.CenterAngle(3));
        Assert.Equal(180, CamelotWheelGeometry.CenterAngle(6));
        double size = CamelotWheelGeometry.Size, r0 = size / 2;
        double Radius((double X, double Y) p) => Math.Sqrt(Math.Pow(p.X - r0, 2) + Math.Pow(p.Y - r0, 2));
        var b = CamelotWheelGeometry.Segment(5, false, size);
        Assert.Equal(r0, Radius(b.OuterStart), 6);
        Assert.Equal(r0, Radius(b.OuterEnd), 6);
        Assert.Equal(CamelotWheelGeometry.MidFraction * r0, Radius(b.InnerStart), 6);
        var a = CamelotWheelGeometry.Segment(5, true, size);
        Assert.Equal(CamelotWheelGeometry.MidFraction * r0, Radius(a.OuterStart), 6);
        Assert.Equal(CamelotWheelGeometry.InnerFraction * r0, Radius(a.InnerEnd), 6);
        var label = CamelotWheelGeometry.LabelPosition(5, true, size);
        Assert.Equal("5A", CamelotWheelGeometry.HitTest(label.X, label.Y, size));
        label = CamelotWheelGeometry.LabelPosition(5, false, size);
        Assert.Equal("5B", CamelotWheelGeometry.HitTest(label.X, label.Y, size));
    }

    [Fact] // [EDGE-bpm-key-search-filters-28]
    public void Wheel_SegmentStyle()
    {
        Assert.Equal((1.0, true, false), CamelotWheelGeometry.SegmentStyle(false, false));
        Assert.Equal((1.0, true, true), CamelotWheelGeometry.SegmentStyle(true, true));
        Assert.Equal((0.3, false, false), CamelotWheelGeometry.SegmentStyle(true, false));
    }

    [Fact] // [AC-bpm-key-search-filters-2] [EDGE-bpm-key-search-filters-19]
    public void RangeMath_MapAndStep()
    {
        for (int v = 40; v <= 170; v += 13)
            Assert.Equal(v, RangeSliderMath.ValueAt(RangeSliderMath.OffsetOf(v, 40, 170, 300), 40, 170, 300));
        Assert.Equal(40, RangeSliderMath.ValueAt(-50, 40, 170, 300));
        Assert.Equal(170, RangeSliderMath.ValueAt(500, 40, 170, 300));
        Assert.Equal(40, RangeSliderMath.ValueAt(10, 40, 170, 0));
        Assert.Equal(40, RangeSliderMath.ValueAt(10, 40, 170, -5));
        Assert.Equal(0, RangeSliderMath.OffsetOf(100, 40, 170, 0));
        Assert.Equal(0, RangeSliderMath.OffsetOf(100, 40, 170, -5));

        Assert.Equal(99, RangeSliderMath.KeyTarget(VirtualKey.Left, 100, 40, 120));
        Assert.Equal(101, RangeSliderMath.KeyTarget(VirtualKey.Right, 100, 40, 120));
        Assert.Equal(99, RangeSliderMath.KeyTarget(VirtualKey.Down, 100, 40, 120));
        Assert.Equal(101, RangeSliderMath.KeyTarget(VirtualKey.Up, 100, 40, 120));
        Assert.Equal(110, RangeSliderMath.KeyTarget(VirtualKey.PageUp, 100, 40, 120));
        Assert.Equal(90, RangeSliderMath.KeyTarget(VirtualKey.PageDown, 100, 40, 120));
        Assert.Equal(40, RangeSliderMath.KeyTarget(VirtualKey.Home, 100, 40, 120));
        Assert.Equal(120, RangeSliderMath.KeyTarget(VirtualKey.End, 100, 40, 120));
        Assert.Equal(120, RangeSliderMath.KeyTarget(VirtualKey.PageUp, 115, 40, 120));
        Assert.Equal(40, RangeSliderMath.KeyTarget(VirtualKey.PageDown, 45, 40, 120));
        Assert.Null(RangeSliderMath.KeyTarget(VirtualKey.A, 100, 40, 120));
    }

    [Fact] // [EDGE-bpm-key-search-filters-22] [EDGE-bpm-key-search-filters-23] [EDGE-bpm-key-search-filters-24] [EDGE-bpm-key-search-filters-25]
    public void RangeMath_PickThumb()
    {
        Assert.Equal(ThumbPick.Lower, RangeSliderMath.PickThumb(80, 90, 120, 40, 170));
        Assert.Equal(ThumbPick.Upper, RangeSliderMath.PickThumb(130, 90, 120, 40, 170));
        Assert.Equal(ThumbPick.Lower, RangeSliderMath.PickThumb(100, 90, 120, 40, 170));
        Assert.Equal(ThumbPick.Upper, RangeSliderMath.PickThumb(115, 90, 120, 40, 170));

        Assert.Equal(ThumbPick.Lower, RangeSliderMath.PickThumb(170, 170, 170, 40, 170));
        Assert.Equal(ThumbPick.Lower, RangeSliderMath.PickThumb(160, 170, 170, 40, 170));
        Assert.Equal(ThumbPick.Lower, RangeSliderMath.TopThumb(170, 170, 40, 170));

        Assert.Equal(ThumbPick.Upper, RangeSliderMath.PickThumb(40, 40, 40, 40, 170));
        Assert.Equal(ThumbPick.Upper, RangeSliderMath.PickThumb(50, 40, 40, 40, 170));
        Assert.Equal(ThumbPick.Upper, RangeSliderMath.TopThumb(40, 40, 40, 170));

        Assert.Equal(ThumbPick.Undecided, RangeSliderMath.PickThumb(100, 100, 100, 40, 170));
        Assert.Equal(ThumbPick.Lower, RangeSliderMath.PickThumb(90, 100, 100, 40, 170));
        Assert.Equal(ThumbPick.Upper, RangeSliderMath.PickThumb(110, 100, 100, 40, 170));
        Assert.Equal(ThumbPick.Undecided, RangeSliderMath.PickThumb(105, 90, 120, 40, 170));
        Assert.Equal(ThumbPick.Lower, RangeSliderMath.ResolveByDirection(-3));
        Assert.Equal(ThumbPick.Upper, RangeSliderMath.ResolveByDirection(3));
        Assert.Equal(ThumbPick.Undecided, RangeSliderMath.ResolveByDirection(0));
    }

    private static Option Song(string name) => new Option { Name = name };

    [Fact] // [AC-bpm-key-search-filters-8]
    public void CountHiddenBySearch_WithPanel()
    {
        var songs = new[] { Song("alpha"), Song("beta"), Song("gamma") };
        Assert.Equal(2, SongMove.CountHiddenBySearch("alp", "T", songs, _ => null, _ => true));
        Assert.Equal(3, SongMove.CountHiddenBySearch("alp", "T", songs, _ => null, s => s.Name != "alpha"));
        Assert.Equal(1, SongMove.CountHiddenBySearch("", "T", songs, _ => null, s => s.Name != "beta"));
        Assert.Equal(SongMove.CountHiddenBySearch("et", "T", songs, _ => null),
            SongMove.CountHiddenBySearch("et", "T", songs, _ => null, _ => true));
    }

    [Fact] // [AC-bpm-key-search-filters-11] [EDGE-bpm-key-search-filters-10]
    public void ExpansionMemory_BoolOverload()
    {
        var mem = new SearchExpansionMemory();
        var states = new Dictionary<string, bool> { ["A"] = false, ["B"] = true };
        mem.OnFilterChanged(true, states, states.Keys.ToList());
        states["A"] = true;
        states["B"] = true;
        mem.OnFilterChanged(true, states, states.Keys.ToList());
        states["B"] = false;
        mem.OnFilterChanged(false, states, states.Keys.ToList());
        Assert.False(states["A"]);
        Assert.True(states["B"]);
        Assert.False(mem.Active);

        var viaString = new SearchExpansionMemory();
        viaString.OnFilterChanged("a", states, states.Keys.ToList());
        Assert.True(viaString.Active);
        viaString.OnFilterChanged("  ", states, states.Keys.ToList());
        Assert.False(viaString.Active);
    }

    [Fact] // [AC-bpm-key-search-filters-8]
    public void CacheKey_FullPathEquivalence()
    {
        foreach (var rel in new[] { "sound/bpmloop/a.scd", @"sound\bpmloop\a.scd" })
            Assert.Equal(Path.Combine(@"C:\Penumbra", "My Mod", rel), Path.Combine(Path.Combine(@"C:\Penumbra", "My Mod"), rel));
    }

    private static readonly Dictionary<string, string?> Tree = new()
    {
        ["root"] = null, ["area"] = "root", ["panel"] = "area", ["box"] = "panel", ["tree"] = "root",
    };

    [Fact] // [EDGE-bpm-key-search-filters-33] [EDGE-bpm-key-search-filters-35]
    public void SearchFocus_IsWithin()
    {
        string? Parent(string n) => Tree.TryGetValue(n, out var p) ? p : null;
        Assert.True(SearchFocus.IsWithin("box", "area", Parent));
        Assert.True(SearchFocus.IsWithin("area", "area", Parent));
        Assert.False(SearchFocus.IsWithin("tree", "area", Parent));
        Assert.False(SearchFocus.IsWithin(null, "area", Parent));
        Assert.False(SearchFocus.IsWithin("orphan", "area", Parent));

    }

    [Fact] // [EDGE-bpm-key-search-filters-42]
    public void SearchFocus_LogicalFallback()
    {
        // Popup content: popupRoot has no visual parent; its logical parent is the Popup inside the area.
        var visual = new Dictionary<string, string?> { ["item"] = "popupRoot", ["popup"] = "box", ["box"] = "area", ["x"] = "area" };
        var logical = new Dictionary<string, string?> { ["popupRoot"] = "popup", ["x"] = "elsewhere" };
        string? V(string n) => visual.TryGetValue(n, out var v) ? v : null;
        string? L(string n) => logical.TryGetValue(n, out var l) ? l : null;
        var chain = SearchFocus.WithLogicalFallback<string>(V, L);
        Assert.True(SearchFocus.IsWithin("item", "area", chain));
        Assert.False(SearchFocus.IsWithin("item", "area", V));
        Assert.Equal("area", chain("x")); // the visual parent wins when there is one
    }

    [Fact] // [EDGE-bpm-key-search-filters-33] [EDGE-bpm-key-search-filters-40] [EDGE-bpm-key-search-filters-42] [EDGE-bpm-key-search-filters-43]
    public void SearchFocus_Decide()
    {
        Assert.Equal(PanelCloseDecision.Stay, SearchFocus.Decide(false, false, false, true, false));
        Assert.Equal(PanelCloseDecision.Stay, SearchFocus.Decide(true, true, false, false, false));
        Assert.Equal(PanelCloseDecision.Stay, SearchFocus.Decide(true, false, true, true, true));
        Assert.Equal(PanelCloseDecision.Close, SearchFocus.Decide(true, false, false, false, false));
        Assert.Equal(PanelCloseDecision.Defer, SearchFocus.Decide(true, false, false, true, false));
        Assert.Equal(PanelCloseDecision.Close, SearchFocus.Decide(true, false, false, true, true));
    }

    // ---- Energy range ----

    private static SearchFilterState Energy(int min, int max, bool includeNone = false)
    {
        var s = new SearchFilterState();
        s.SetEnergyMin(min);
        s.SetEnergyMax(max);
        s.IncludeNoEnergy = includeNone;
        return s;
    }

    [Fact] // [AC-energy-filter-1] [EDGE-energy-filter-4]
    public void Energy_InclusiveRange()
    {
        var s = Energy(5, 8);
        Assert.True(s.Passes("S [E5]", null, null));
        Assert.True(s.Passes("S [E8]", null, null));
        Assert.False(s.Passes("S [E4]", null, null));
        Assert.False(s.Passes("S [E9]", null, null));
        Assert.True(s.EnergyActive);
        Assert.True(s.IsActive);
    }

    [Fact] // [AC-energy-filter-1] [EDGE-energy-filter-11]
    public void Energy_CombinesWithBpmAndKey()
    {
        var s = Energy(5, 8);
        s.SetBpmMin(100);
        s.SetBpmMax(120);
        Assert.True(s.Passes("S [E6]", 110, null));
        Assert.False(s.Passes("S [E6]", 130, null));
        Assert.False(s.Passes("S [E9]", 110, null));
        Assert.True(s.PickKey("8A"));
        Assert.True(s.Passes("S [E6]", 110, "Am"));
        Assert.False(s.Passes("S [E6]", 110, "F#"));
    }

    [Fact] // [AC-energy-filter-1] [AC-energy-filter-3]
    public void Energy_OneSidedRangeIsActive()
    {
        var upper = Energy(1, 8);
        Assert.True(upper.EnergyActive);
        Assert.Equal(FilterChipKind.Energy, Assert.Single(upper.Chips()).Kind);
        Assert.False(upper.Passes("S [E9]", null, null));
        Assert.True(upper.Passes("S [E1]", null, null));
        var lower = Energy(5, 10);
        Assert.True(lower.EnergyActive);
        Assert.Equal(FilterChipKind.Energy, Assert.Single(lower.Chips()).Kind);
        Assert.True(lower.Passes("S [E10]", null, null));
        Assert.False(lower.Passes("S [E4]", null, null));
    }

    [Fact] // [AC-energy-filter-2]
    public void Energy_OutOfRangeValueCountsAsNone()
    {
        var s = Energy(5, 8);
        Assert.False(s.Matches(null, null, 11));
        Assert.False(s.Matches(null, null, 0));
        s.IncludeNoEnergy = true;
        Assert.True(s.Matches(null, null, 11));
        Assert.True(s.Matches(null, null, 0));
    }

    [Fact] // [AC-energy-filter-2]
    public void Energy_NoTag_HiddenUnlessIncluded()
    {
        var s = Energy(5, 8);
        Assert.False(s.Passes("Song (128 BPM)", 128, "Am"));
        s.IncludeNoEnergy = true;
        Assert.True(s.Passes("Song (128 BPM)", 128, "Am"));
        Assert.False(s.Passes("S [E9]", 128, "Am"));
    }

    [Fact] // [AC-energy-filter-3] [EDGE-energy-filter-9]
    public void Energy_FullRangeIsOff()
    {
        var s = new SearchFilterState();
        Assert.Equal(1, s.EnergyMin);
        Assert.Equal(10, s.EnergyMax);
        Assert.False(s.EnergyActive);
        Assert.Empty(s.Chips());
        s.IncludeNoEnergy = true;
        Assert.False(s.IsActive);
        Assert.Empty(s.Chips());
        Assert.True(s.Passes("Song", null, null));
        var full = Energy(1, 10);
        Assert.False(full.EnergyActive);
        Assert.False(full.IsActive);
    }

    [Fact] // [AC-energy-filter-4] [EDGE-energy-filter-14]
    public void Chips_BpmEnergyKeyOrder_RemoveEnergy()
    {
        var s = Energy(3, 6, includeNone: true);
        s.SetBpmMin(100);
        s.PickKey("8A");
        Assert.Equal(new[] { FilterChipKind.Bpm, FilterChipKind.Energy, FilterChipKind.Key }, s.Chips().Select(c => c.Kind));
        s.Remove(s.Chips()[1]);
        Assert.Equal((1, 10), (s.EnergyMin, s.EnergyMax));
        Assert.True(s.IncludeNoEnergy);
        Assert.True(s.BpmActive && s.KeyActive);

        var t = Energy(3, 6);
        t.SetBpmMin(100);
        t.PickKey("8A");
        t.Remove(new FilterChip(FilterChipKind.Bpm, null));
        t.Remove(t.Chips().Single(c => c.Kind == FilterChipKind.Key));
        Assert.Equal((3, 6), (t.EnergyMin, t.EnergyMax));
        Assert.Equal(FilterChipKind.Energy, Assert.Single(t.Chips()).Kind);
    }

    [Fact] // [AC-energy-filter-5]
    public void Reset_ClearsEnergy()
    {
        var s = Energy(3, 4, includeNone: true);
        s.SetBpmMin(100);
        s.PickKey("8A");
        s.Reset();
        Assert.Equal((1, 10), (s.EnergyMin, s.EnergyMax));
        Assert.False(s.IncludeNoEnergy);
        Assert.False(s.IsActive);
    }

    [Theory] // [EDGE-energy-filter-1]
    [InlineData("S [E1]", 1)]
    [InlineData("S [E10]", 10)]
    [InlineData("S [e7]", 7)]
    [InlineData("S [E0]", null)]
    [InlineData("S [E11]", null)]
    [InlineData("S [E 7]", null)]
    [InlineData("S E7", null)]
    [InlineData("S [Ex]", null)]
    [InlineData(null, null)]
    [InlineData("", null)]
    public void EnergyOf_TagForms(string? name, int? expected)
    {
        Assert.Equal(expected, OptionStatsNaming.EnergyOf(name));
        Assert.Equal(OptionStatsNaming.HasEnergy(name), OptionStatsNaming.EnergyOf(name).HasValue);
    }

    [Fact] // [EDGE-energy-filter-2]
    public void EnergyOf_AnyPlacement()
    {
        var s = Energy(3, 7);
        foreach (var (name, e) in new[] { ("[E3] Song", 3), ("Song [E7] (128 BPM) [8A Am]", 7), ("Song (128 BPM) [E7]", 7) })
        {
            Assert.Equal(e, OptionStatsNaming.EnergyOf(name));
            Assert.True(s.Passes(name, null, null), name);
        }
    }

    [Fact] // [EDGE-energy-filter-3]
    public void EnergyOf_LastTagWins()
    {
        // The last tag is the one Re-rank rewrites (StatsNameParts.ReplaceEnergy) and Cue-cumber reads.
        Assert.Equal(7, OptionStatsNaming.EnergyOf("[E3] Song [E7]"));
        Assert.True(Energy(7, 7).Passes("[E3] Song [E7]", null, null));
        Assert.False(Energy(3, 3).Passes("[E3] Song [E7]", null, null));
        var (reranked, _) = Pickles_Playlist_Editor.Tools.StatsNameParts.ReplaceEnergy(Pickles_Playlist_Editor.Tools.StatsNameParts.Parse("Song [E3] [E7] (128 BPM)"), 128, null, null, 5,
            new OptionStatsNaming.Parts(Bpm: true, Key: false, Camelot: false, Length: false));
        Assert.Equal(5, OptionStatsNaming.EnergyOf(reranked));
    }

    [Fact] // [EDGE-energy-filter-5]
    public void Energy_SingleValueRange()
    {
        var s = Energy(7, 7);
        Assert.True(s.Passes("S [E7]", null, null));
        Assert.False(s.Passes("S [E6]", null, null));
        Assert.False(s.Passes("S [E8]", null, null));
    }

    [Fact] // [AC-energy-filter-11] [EDGE-energy-filter-25]
    public void RangeMath_EnergyScale()
    {
        const double track = 212, step = track / 9.0;
        for (int v = 1; v <= 10; v++)
            Assert.Equal(v, RangeSliderMath.ValueAt(RangeSliderMath.OffsetOf(v, 1, 10, track), 1, 10, track));
        Assert.Equal(1, RangeSliderMath.ValueAt(-50, 1, 10, track));
        Assert.Equal(10, RangeSliderMath.ValueAt(500, 1, 10, track));
        Assert.Equal(4, RangeSliderMath.ValueAt(RangeSliderMath.OffsetOf(4, 1, 10, track) + 0.4 * step, 1, 10, track));
        Assert.Equal(5, RangeSliderMath.ValueAt(RangeSliderMath.OffsetOf(4, 1, 10, track) + 0.6 * step, 1, 10, track));
        Assert.Equal(1, RangeSliderMath.KeyTarget(VirtualKey.Left, 1, 1, 5));
        Assert.Equal(5, RangeSliderMath.KeyTarget(VirtualKey.Right, 5, 1, 5));
        Assert.Equal(4, RangeSliderMath.KeyTarget(VirtualKey.Right, 3, 1, 5));
        Assert.Equal(10, RangeSliderMath.KeyTarget(VirtualKey.PageUp, 3, 3, 10));
        Assert.Equal(1, RangeSliderMath.KeyTarget(VirtualKey.PageDown, 8, 1, 8));
        Assert.Equal(2, RangeSliderMath.KeyTarget(VirtualKey.Home, 6, 2, 9));
        Assert.Equal(9, RangeSliderMath.KeyTarget(VirtualKey.End, 6, 2, 9));
        Assert.Equal(ThumbPick.Undecided, RangeSliderMath.PickThumb(7, 7, 7, 1, 10));
        Assert.Equal(ThumbPick.Lower, RangeSliderMath.PickThumb(10, 10, 10, 1, 10));
        Assert.Equal(ThumbPick.Lower, RangeSliderMath.TopThumb(10, 10, 1, 10));
        Assert.Equal(ThumbPick.Upper, RangeSliderMath.PickThumb(1, 1, 1, 1, 10));
        Assert.Equal(ThumbPick.Upper, RangeSliderMath.TopThumb(1, 1, 1, 10));
    }

    [Fact] // [EDGE-energy-filter-30]
    public void Energy_SliderBackToEnds_TurnsOff()
    {
        var s = new SearchFilterState();
        s.SetEnergyMin(3);
        s.SetEnergyMax(8);
        Assert.True(s.IsActive);
        s.SetEnergyMin(1);
        s.SetEnergyMax(10);
        Assert.False(s.EnergyActive);
        Assert.False(s.IsActive);
        Assert.Empty(s.Chips());
        Assert.True(s.Passes("Song (128 BPM)", 128, "Am"));
    }

    [Fact] // [EDGE-energy-filter-6]
    public void SetEnergy_Clamps()
    {
        var s = new SearchFilterState();
        s.SetEnergyMax(5);
        s.SetEnergyMin(8);
        Assert.Equal(5, s.EnergyMin);
        var t = new SearchFilterState();
        t.SetEnergyMin(6);
        t.SetEnergyMax(2);
        Assert.Equal(6, t.EnergyMax);
        var u = new SearchFilterState();
        u.SetEnergyMin(0);
        Assert.Equal(1, u.EnergyMin);
        u.SetEnergyMax(99);
        Assert.Equal(10, u.EnergyMax);
        u.SetEnergyMin(-3);
        Assert.Equal(1, u.EnergyMin);
    }

    [Fact] // [EDGE-energy-filter-10]
    public void Energy_IndependentOfBpmKeyUnanalysed()
    {
        var e = Energy(5, 8);
        Assert.True(e.Passes("S [E6]", null, null));
        e.IncludeUnanalysed = true;
        Assert.False(e.Passes("S", 120, "Am"));

        var b = Bpm(100, 120);
        Assert.True(b.Passes("S", 110, null));
        b.IncludeNoEnergy = true;
        Assert.False(b.Passes("S", null, null));
    }

    [Fact] // [EDGE-energy-filter-12]
    public void Energy_HalfDoubleNoEffect()
    {
        var s = Energy(5, 8);
        s.HalfDoubleTime = true;
        Assert.False(s.Passes("S [E4]", null, null));
        Assert.False(s.Passes("S [E10]", null, null));
    }

    [Fact] // [EDGE-energy-filter-13]
    public void Energy_OffPlaceholderHidden()
    {
        Assert.False(Energy(5, 8, includeNone: true).Passes("Off", null, null));
    }

    [Fact] // [EDGE-energy-filter-15]
    public void Energy_OnlyMakesFilterActive()
    {
        var s = Energy(5, 8);
        Assert.True(s.IsActive);
        var songs = new[] { Song("a [E6]"), Song("b [E2]"), Song("c") };
        Assert.Equal(2, SongMove.CountHiddenBySearch("", "T", songs, _ => null, o => s.Passes(o.Name, null, null)));
    }

    [Fact] // [EDGE-energy-filter-17] [EDGE-energy-filter-18]
    public void Energy_TagOnly_NoCacheFallback()
    {
        var s = Energy(5, 8);
        Assert.False(s.Passes("Song", 120, "Am"));
        Assert.False(s.Passes("Song", null, null));
        s.IncludeNoEnergy = true;
        Assert.True(s.Passes("Song", 120, "Am"));
        var passes = typeof(SearchFilterState).GetMethod("Passes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(new[] { typeof(string), typeof(int?), typeof(string) }, passes.GetParameters().Select(p => p.ParameterType));
    }
}
