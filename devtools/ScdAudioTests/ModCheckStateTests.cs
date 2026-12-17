using Xunit;
using System.ComponentModel;
using Pickles_Playlist_Editor.Utils;

namespace ScdAudioTests;

/// <summary>The searchable mod picker's model: order, filter and ticks.</summary>
public class ModCheckStateTests
{
    private static ModCheckRow Row(string name, int count = 1, bool selectable = true, params string[] paths) =>
        new() { Name = name, Label = name, Count = count, Selectable = selectable,
                Paths = paths.Length == 0 ? new[] { "sound/bpmloop.scd" } : paths };

    private static ModCheckState State(params ModCheckRow[] rows)
    {
        var state = new ModCheckState();
        state.SetRows(rows);
        return state;
    }

    // [AC-vfx-mod-repoint-7] [EDGE-vfx-mod-repoint-19]
    [Fact]
    public void Matches_NameOrPath_CaseInsensitive_AllTokens()
    {
        var row = Row("DJ Pickles Base DJ Mod for All V6.45", paths: "sound/bpmloop.scd");
        Assert.True(ModCheckState.Matches(row, "pickles"));
        Assert.True(ModCheckState.Matches(row, "PICKLES 6.45"));
        Assert.True(ModCheckState.Matches(row, "BPMLOOP"));
        Assert.True(ModCheckState.Matches(row, "pickles bpmloop"));
        Assert.False(ModCheckState.Matches(row, "pickles lilly"));
        Assert.False(ModCheckState.Matches(row, "dam.scd"));
    }

    // [AC-vfx-mod-repoint-7]
    [Fact]
    public void Matches_IgnoresAccents()
    {
        Assert.True(ModCheckState.Matches(Row("Café Beats"), "cafe"));
        Assert.True(ModCheckState.Matches(Row("Ärger FX"), "arger"));
        Assert.False(ModCheckState.Matches(Row("Café Beats"), "cafes"));
    }

    // [EDGE-vfx-mod-repoint-18]
    [Fact]
    public void Visible_EmptyOrWhitespace_AllRows()
    {
        var state = State(Row("a"), Row("b"), Row("c"));
        Assert.Equal(3, state.Visible(null).Count);
        Assert.Equal(3, state.Visible("").Count);
        Assert.Equal(3, state.Visible("   ").Count);
    }

    // [EDGE-vfx-mod-repoint-18]
    [Fact]
    public void Visible_NoMatch_Empty()
    {
        var state = State(Row("a"), Row("b"));
        Assert.Empty(state.Visible("zzz"));
    }

    // [AC-vfx-mod-repoint-7] [EDGE-vfx-mod-repoint-20]
    [Fact]
    public void Filter_HidesButKeepsTicks()
    {
        var a = Row("alpha"); var b = Row("beta"); var c = Row("gamma");
        var state = State(a, b, c);
        a.IsChecked = true;
        b.IsChecked = true;

        var visible = state.Visible("alpha");
        Assert.Single(visible);
        Assert.Same(a, visible[0]);
        Assert.Equal(new[] { "alpha", "beta" }, state.TickedNames.OrderBy(n => n));
        Assert.True(b.IsChecked);
    }

    // [AC-vfx-mod-repoint-7] [EDGE-vfx-mod-repoint-21]
    [Fact]
    public void DisabledRow_VisibleWhenMatching_CannotBeTicked()
    {
        var off = Row("music mod", selectable: false);
        var state = State(off, Row("fx"));
        Assert.Contains(off, state.Visible("music"));
        off.IsChecked = true;
        Assert.False(off.IsChecked);
        Assert.Empty(state.TickedNames);
    }

    // [AC-vfx-mod-repoint-1]
    [Fact]
    public void NewState_NothingTicked()
    {
        var state = State(Row("a"), Row("b"));
        Assert.Empty(state.TickedNames);
        Assert.All(state.Rows, r => Assert.False(r.IsChecked));
    }

    // [AC-vfx-mod-repoint-8] [EDGE-vfx-mod-repoint-22]
    [Fact]
    public void SetRows_CarriesTicksOnlyForPresentSelectable()
    {
        var a = Row("a"); var b = Row("b"); var c = Row("c");
        var state = State(a, b, c);
        a.IsChecked = b.IsChecked = c.IsChecked = true;

        // a is gone, B is now disabled, c stays tickable (matched case-insensitively).
        state.SetRows(new[] { Row("B", selectable: false), Row("C"), Row("d") });

        Assert.Equal(new[] { "C" }, state.TickedNames);
    }

    // [AC-vfx-mod-repoint-6]
    [Fact]
    public void TickedChanged_FiresOnTickAndUntick()
    {
        var a = Row("a");
        var state = State(a);
        int fired = 0;
        state.TickedChanged += (_, _) => fired++;
        a.IsChecked = true;
        a.IsChecked = false;
        Assert.Equal(2, fired);
    }

    // [AC-vfx-mod-repoint-6]
    [Fact]
    public void ModCheckRow_IsPublic_RaisesPropertyChangedForIsChecked()
    {
        Assert.True(typeof(ModCheckRow).IsPublic);
        var row = Row("a");
        var names = new List<string?>();
        ((INotifyPropertyChanged)row).PropertyChanged += (_, e) => names.Add(e.PropertyName);
        row.IsChecked = true;
        row.IsChecked = true; // no change, no event
        Assert.Equal(new[] { nameof(ModCheckRow.IsChecked) }, names);
    }

    // [AC-vfx-mod-repoint-11] [EDGE-vfx-mod-repoint-26] [EDGE-vfx-mod-repoint-27]
    [Fact]
    public void Order_SelectableFirst_ThenCountDesc_ThenNameIgnoreCase()
    {
        var input = new[]
        {
            Row("Beta", 5), Row("alpha", 5), Row("Gamma", 40, selectable: false),
            Row("delta", 30), Row("Echo", 1, selectable: false),
        };
        var sorted = ModCheckOrder.Sort(input, r => r.Selectable, r => r.Count, r => r.Name);
        Assert.Equal(new[] { "delta", "alpha", "Beta", "Gamma", "Echo" }, sorted.Select(r => r.Name));
    }

    // [EDGE-vfx-mod-repoint-26]
    [Fact]
    public void Order_IsStableForIdenticalKeys()
    {
        var input = new[] { Row("mod", 3), Row("MOD", 3), Row("Mod", 3) };
        var sorted = ModCheckOrder.Sort(input, r => r.Selectable, r => r.Count, r => r.Name);
        Assert.Equal(new[] { "mod", "MOD", "Mod" }, sorted.Select(r => r.Name));
    }

    // [AC-vfx-mod-repoint-11] [EDGE-vfx-mod-repoint-28]
    [Fact]
    public void SetRows_SortsAndVisiblePreservesOrder()
    {
        var state = State(Row("x small", 1), Row("y big", 9), Row("x mid", 5), Row("z off", 50, selectable: false));
        Assert.Equal(new[] { "y big", "x mid", "x small", "z off" }, state.Rows.Select(r => r.Name));
        Assert.Equal(new[] { "x mid", "x small" }, state.Visible("x").Select(r => r.Name));

        state.Rows.Single(r => r.Name == "x small").IsChecked = true;
        state.SetRows(new[] { Row("x small", 20), Row("y big", 9), Row("x mid", 5) });
        Assert.Equal(new[] { "x small", "y big", "x mid" }, state.Rows.Select(r => r.Name));
        Assert.Equal(new[] { "x small" }, state.TickedNames);
    }
}
