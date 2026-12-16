using System.Text;
using Pickles_Playlist_Editor.Utils;
using Pickles_Playlist_Editor.Utils.Avfx;
using Xunit;
using F = ScdAudioTests.DanceFixtures;

namespace ScdAudioTests;

/// <summary>Format-level tests for stripping emitter sounds out of an .avfx.</summary>
public sealed class AvfxSoundStripTests
{
    private const string Fire = "sound/ocn/firedance.scd";

    // ---- raw-byte builder, independent of AvfxChunk ----

    private static byte[] Tag(string name)
    {
        var tag = new byte[4];
        var ascii = Encoding.ASCII.GetBytes(name);
        for (int i = 0; i < ascii.Length; i++) tag[ascii.Length - 1 - i] = ascii[i];
        return tag;
    }

    private static byte[] Chunk(string name, byte[] body, byte[]? pad = null)
    {
        int padLength = ((body.Length + 3) & ~3) - body.Length;
        pad ??= new byte[padLength];
        Assert.Equal(padLength, pad.Length);
        return Tag(name).Concat(BitConverter.GetBytes(body.Length)).Concat(body).Concat(pad).ToArray();
    }

    private static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    private static byte[] Int(int v) => BitConverter.GetBytes(v);
    private static byte[] Text(string s) => Encoding.ASCII.GetBytes(s + "\0");

    /// <summary>Root with a non-zero leaf pad, a loud and a silent emitter, and trailing bytes.</summary>
    private static byte[] RawFile(byte[]? trailing = null) => Cat(
        Chunk("AVFX", Cat(
            Chunk("Ver", Int(0x20110913)),
            Chunk("Name", Encoding.ASCII.GetBytes("flame"), new byte[] { 0xAA, 0xBB, 0xCC }),
            Chunk("Emit", Cat(Chunk("EVT", Int(1)), Chunk("SdNm", Text(Fire)), Chunk("SdNo", Int(0)))),
            Chunk("Emit", Cat(Chunk("EVT", Int(2)), Chunk("SdNo", Int(-1)))))),
        trailing ?? new byte[] { 1, 2, 3, 4 });

    /// <summary>
    /// The expected strip, worked out on raw bytes: each SdNm inside an Emit is cut out, the SdNo after it set
    /// to -1, and the Emit and root sizes reduced by what was cut.
    /// </summary>
    private static byte[] Splice(byte[] input)
    {
        var bytes = (byte[])input.Clone();
        int Size(int at) => BitConverter.ToInt32(bytes, at + 4);
        string Name(int at) => Encoding.ASCII.GetString(bytes, at, 4).TrimEnd('\0');
        var cuts = new List<(int At, int Length)>();
        int rootEnd = 8 + Size(0), removedTotal = 0;
        for (int o = 8, next; o < rootEnd; o = next)
        {
            next = o + 8 + ((Size(o) + 3) & ~3);
            if (Name(o) != "timE") continue;
            int end = o + 8 + Size(o), removed = 0;
            for (int c = o + 8; c < end; c += 8 + ((Size(c) + 3) & ~3))
            {
                if (Name(c) == "mNdS") { int length = 8 + ((Size(c) + 3) & ~3); cuts.Add((c, length)); removed += length; }
                else if (Name(c) == "oNdS" && removed > 0) BitConverter.GetBytes(-1).CopyTo(bytes, c + 8);
            }
            BitConverter.GetBytes(Size(o) - removed).CopyTo(bytes, o + 4);
            removedTotal += removed;
        }
        BitConverter.GetBytes(Size(0) - removedTotal).CopyTo(bytes, 4);
        var list = bytes.ToList();
        foreach (var (at, length) in cuts.OrderByDescending(c => c.At)) list.RemoveRange(at, length);
        return list.ToArray();
    }

    // ---- tests ----

    [Fact] // [AC-dance-vfx-strip-sound-2] [EDGE-dance-vfx-strip-sound-16]
    public void Strip_EqualsIndependentSplice_RawBytes()
    {
        byte[] input = RawFile();
        byte[]? stripped = AvfxSoundStrip.Strip(input);
        Assert.NotNull(stripped);
        Assert.Equal(Splice(input), stripped);
        Assert.Equal(input.Length - 32, stripped!.Length);
    }

    [Fact] // [AC-dance-vfx-strip-sound-2] [EDGE-dance-vfx-strip-sound-16]
    public void Strip_TwoLoudEmitters_EqualsIndependentSplice()
    {
        byte[] input = Cat(
            Chunk("AVFX", Cat(
                Chunk("Ver", Int(0x20110913)),
                Chunk("Emit", Cat(Chunk("SdNm", Text("sound/a/one_long_name.scd")), Chunk("SdNo", Int(0)), Chunk("EVT", Int(1)))),
                Chunk("Name", Encoding.ASCII.GetBytes("x"), new byte[] { 7, 7, 7 }),
                Chunk("Emit", Cat(Chunk("EVT", Int(2)), Chunk("SdNm", Text("sound/b.scd")), Chunk("SdNo", Int(1)))))),
            new byte[] { 5, 6 });
        byte[]? stripped = AvfxSoundStrip.Strip(input);
        Assert.Equal(Splice(input), stripped);
        Assert.Empty(AvfxSoundPath.RequestedSounds(stripped!));
    }

    [Fact] // [AC-dance-vfx-strip-sound-2]
    public void Strip_RemovesSdNmAndSetsSdNoMinusOne()
    {
        var root = AvfxChunk.Parse(AvfxSoundStrip.Strip(F.LoudAvfx())!);
        var emitters = root.All("Emit").ToList();
        Assert.All(emitters, e => Assert.Null(e.Child("SdNm")));
        Assert.All(emitters, e => Assert.Equal(-1, e.ReadInt("SdNo")));
        Assert.Empty(AvfxSoundPath.RequestedSounds(root.ToBytes()));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-1]
    public void Strip_MixedEmitters_OnlyLoudOnesChanged()
    {
        byte[] input = F.Avfx(emitters: new[]
        {
            F.Emitter(Fire), F.Emitter(soundNo: -1), F.Emitter("sound/b.scd", 3), F.Emitter(soundNo: 0),
        });
        var after = AvfxChunk.Parse(AvfxSoundStrip.Strip(input)!).All("Emit").ToList();
        var before = AvfxChunk.Parse(input).All("Emit").ToList();
        Assert.Equal(new[] { -1, -1, -1, 0 }, after.Select(e => e.ReadInt("SdNo")));
        Assert.Equal(before[1].ToBytesForTest(), after[1].ToBytesForTest());
        Assert.Equal(before[3].ToBytesForTest(), after[3].ToBytesForTest());
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-2]
    public void Strip_SdNmWithoutSdNo_ReturnsNull() =>
        Assert.Null(AvfxSoundStrip.Strip(F.Avfx(emitters: new[] { F.Emitter(Fire, soundNo: null) })));

    [Fact] // [EDGE-dance-vfx-strip-sound-2]
    public void Strip_TwoSdNoOrWrongSize_ReturnsNull()
    {
        var two = F.Emitter(Fire, 0, AvfxChunk.Leaf("SdNo", Int(0)));
        Assert.Null(AvfxSoundStrip.Strip(F.Avfx(emitters: new[] { two })));
        var wrong = AvfxChunk.Container("Emit", new[]
        {
            AvfxChunk.Leaf("SdNm", AvfxChunk.TextBytes(Fire)), AvfxChunk.Leaf("SdNo", new byte[] { 0, 0 }),
        });
        Assert.Null(AvfxSoundStrip.Strip(F.Avfx(emitters: new[] { wrong })));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-3]
    public void CarriedAvfxBytes_TopLevelSdNm_ReturnsNull() =>
        Assert.Null(DanceEffectCarry.CarriedAvfxBytes(F.Avfx(sound: Fire), out _));

    [Fact] // [EDGE-dance-vfx-strip-sound-4]
    public void CarriedAvfxBytes_StrippableEmitterPlusRawScd_ReturnsNull() =>
        Assert.Null(DanceEffectCarry.CarriedAvfxBytes(F.LoudAvfx(raw: new[] { "sound/other/x.scd" }), out _));

    [Fact] // [AC-dance-vfx-strip-sound-7]
    public void CarriedAvfxBytes_CleanFile_ReturnsSameInstanceNotStripped()
    {
        byte[] clean = F.Avfx(emitters: new[] { F.Emitter(soundNo: -1) });
        Assert.Same(clean, DanceEffectCarry.CarriedAvfxBytes(clean, out bool stripped));
        Assert.False(stripped);
    }

    [Fact] // [AC-dance-vfx-strip-sound-2]
    public void CarriedAvfxBytes_Loud_ReturnsStrippedSilent()
    {
        byte[]? bytes = DanceEffectCarry.CarriedAvfxBytes(F.LoudAvfx(), out bool stripped);
        Assert.True(stripped);
        Assert.False(DanceEffectCarry.RequestsSound(bytes!));
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-5]
    public void Strip_GarbageOrTruncated_ReturnsNullNoThrow()
    {
        var random = new Random(7);
        var garbage = new byte[300];
        random.NextBytes(garbage);
        Assert.Null(AvfxSoundStrip.Strip(garbage));
        Assert.Null(AvfxSoundStrip.Strip(Cat(Tag("AVFX"), Int(int.MaxValue))));
        Assert.Null(AvfxSoundStrip.Strip(Array.Empty<byte>()));
        byte[] valid = RawFile();
        for (int cut = 1; cut < valid.Length; cut += 5)
            Assert.Null(AvfxSoundStrip.Strip(valid[..cut]));
    }

    public static IEnumerable<object[]> SizeFields()
    {
        // Offsets in RawFile(): root size, loud Emit size, its SdNm size, its SdNo size.
        int emit = 8 + 12 + 16;
        var fields = new[] { 4, emit + 4, emit + 8 + 12 + 4, emit + 8 + 12 + 32 + 4 };
        foreach (int field in fields)
            foreach (int value in new[] { -1, 0, 1, 3, int.MaxValue, int.MinValue })
                yield return new object[] { field, value };
        foreach (int field in fields) yield return new object[] { field, int.MinValue + 1 };
    }

    [Theory] // [EDGE-dance-vfx-strip-sound-5]
    [MemberData(nameof(SizeFields))]
    public void Strip_FuzzedSizeFields_NeverThrows_NeverLoud(int field, int value)
    {
        byte[] input = RawFile();
        BitConverter.GetBytes(value).CopyTo(input, field);
        var result = DanceEffectCarry.CarriedAvfxBytes(input, out _);
        Assert.True(result == null || !DanceEffectCarry.RequestsSound(result));
        _ = AvfxSoundStrip.Strip(input);
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-5]
    public void Strip_SizeFieldOneMore_NeverThrows_NeverLoud()
    {
        int emit = 8 + 12 + 16;
        foreach (int field in new[] { 4, emit + 4, emit + 8 + 12 + 4, emit + 8 + 12 + 32 + 4 })
        {
            byte[] input = RawFile();
            BitConverter.GetBytes(BitConverter.ToInt32(input, field) + 1).CopyTo(input, field);
            var result = DanceEffectCarry.CarriedAvfxBytes(input, out _);
            Assert.True(result == null || !DanceEffectCarry.RequestsSound(result));
        }
    }

    [Fact] // [EDGE-dance-vfx-strip-sound-23]
    public void Strip_LeavesInputUnchanged()
    {
        byte[] loud = RawFile(), before = (byte[])loud.Clone();
        Assert.NotNull(AvfxSoundStrip.Strip(loud));
        Assert.Equal(before, loud);

        byte[] bad = F.Avfx(emitters: new[] { F.Emitter(Fire, soundNo: null) }), badBefore = (byte[])bad.Clone();
        Assert.Null(AvfxSoundStrip.Strip(bad));
        Assert.Equal(badBefore, bad);
    }

    [Fact] // regression: offsets used by the fuzz cases point at the fields they name
    public void RawFile_FieldOffsets()
    {
        byte[] input = RawFile();
        int emit = 8 + 12 + 16;
        Assert.Equal("timE", Encoding.ASCII.GetString(input, emit, 4));
        Assert.Equal("mNdS", Encoding.ASCII.GetString(input, emit + 8 + 12, 4));
        Assert.Equal("oNdS", Encoding.ASCII.GetString(input, emit + 8 + 12 + 32, 4));
    }
}

internal static class AvfxChunkTestExtensions
{
    /// <summary>A chunk's bytes as a standalone root, for comparing subtrees.</summary>
    public static byte[] ToBytesForTest(this AvfxChunk chunk) => AvfxChunk.Container("X", new[] { chunk.Clone() }).ToBytes();
}
