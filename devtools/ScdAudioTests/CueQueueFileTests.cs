using Pickles_Playlist_Editor.Utils;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace ScdAudioTests;

public class CueQueueFileTests
{
    private const string Sample = """
    {
      "$type": "PicklesPlayback.Configuration, PicklesPlayback",
      "Version": 1,
      "SavedQueues": [
        {"Name":"Dec 7th, 2026","SavedUtc":"2026-12-07T18:54:24.2989289Z","Items":[
          {"$type":"PicklesPlayback.QueueItemData, PicklesPlayback","ModDirectory":"Gimme Pickle's DJ Muzik, Movez, and VFX","GroupName":"Next 1","OptionName":"Enjoy The Silence [E1] (112 BPM) [10A Bm] (00:04:11)"},
          {"$type":"PicklesPlayback.QueueItemData, PicklesPlayback","ModDirectory":"Gimme Pickle's DJ Muzik, Movez, and VFX","GroupName":"Blends","OptionName":"Small Town Scandal (127 BPM) [10B D] (00:08:22)"}]},
        {"Name":"Dec 12th, 2026","SavedUtc":"2026-12-12T18:45:53.209443Z","Items":[
          {"ModDirectory":"Gimme Pickle's DJ Muzik, Movez, and VFX","GroupName":"Dec 9, 2026","OptionName":"Time After Time [E5] (124 BPM) [8B C] (00:02:40)"}]}
      ]
    }
    """;

    [Fact] // [AC-cue-queue-blend-it-1]
    public void Parse_RealSample_NewestFirst()
    {
        var queues = CueQueueFile.Parse(Sample);
        Assert.Equal(new[] { "Dec 12th, 2026", "Dec 7th, 2026" }, queues.Select(q => q.Name));
        Assert.Equal(2, queues[1].Items.Count);
        Assert.Equal("Next 1", queues[1].Items[0].GroupName);
        Assert.Equal("Enjoy The Silence [E1] (112 BPM) [10A Bm] (00:04:11)", queues[1].Items[0].OptionName);
        Assert.Equal(new DateTime(2026, 12, 12, 18, 45, 53, DateTimeKind.Utc), queues[0].SavedUtc!.Value.AddTicks(-(queues[0].SavedUtc!.Value.Ticks % TimeSpan.TicksPerSecond)));
    }

    [Fact] // [AC-cue-queue-blend-it-1]
    public void Parse_UndatedSortsLast()
    {
        var q = CueQueueFile.Parse("""
        {"SavedQueues":[
          {"Name":"Old","SavedUtc":"2026-01-01T00:00:00Z","Items":[]},
          {"Name":"Undated","Items":[]},
          {"Name":"New","SavedUtc":"2026-12-01T00:00:00Z","Items":[]}]}
        """);
        Assert.Equal(new[] { "New", "Old", "Undated" }, q.Select(x => x.Name));
    }

    [Fact] // [EDGE-cue-queue-blend-it-2]
    public void Parse_Malformed_Throws()
    {
        Assert.Throws<CueQueueFileException>(() => CueQueueFile.Parse("{ not json"));
        Assert.Throws<CueQueueFileException>(() => CueQueueFile.Parse("[1,2]"));
    }

    [Fact] // [EDGE-cue-queue-blend-it-2]
    public void Read_OverCap_Throws()
    {
        string path = Path.Combine(Path.GetTempPath(), "cueq_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, Sample);
            Assert.Throws<CueQueueFileException>(() => CueQueueFile.Read(path, maxBytes: 100));
            Assert.Equal(2, CueQueueFile.Read(path).Count);
            Assert.Throws<CueQueueFileException>(() => CueQueueFile.Read(path + ".missing"));
        }
        finally { File.Delete(path); }
    }

    [Fact] // [EDGE-cue-queue-blend-it-3]
    public void Parse_NoSavedQueues_Empty()
    {
        Assert.Empty(CueQueueFile.Parse("{}"));
        Assert.Empty(CueQueueFile.Parse("""{"SavedQueues":[]}"""));
        Assert.Empty(CueQueueFile.Parse("""{"SavedQueues":{}}"""));
        Assert.Empty(CueQueueFile.Parse("""{"SavedQueues":[{"Name":"  ","Items":[]},{"Items":[]}]}"""));
    }

    [Fact] // [EDGE-cue-queue-blend-it-4]
    public void Parse_SkipsInvalidItems_IgnoresType()
    {
        var q = CueQueueFile.Parse("""
        {"SavedQueues":[{"Name":"Q","Items":[
          {"$type":"System.IO.FileInfo, System.IO.FileSystem","ModDirectory":"M","GroupName":"G","OptionName":"A"},
          {"ModDirectory":"","GroupName":"G","OptionName":"B"},
          {"ModDirectory":"M","GroupName":"G"},
          {"ModDirectory":"M","GroupName":"G","OptionName":{}},
          "junk"]}]}
        """).Single();
        Assert.Equal("A", q.Items.Single().OptionName);
        Assert.Null(q.SavedUtc); // no date sorts last

        string src = File.ReadAllText(Path.Combine(RuntimeTargetTests.RepoRoot(), "Utils/CueQueue/CueQueueFile.cs"));
        Assert.DoesNotContain("TypeNameHandling", src);
        Assert.DoesNotContain("DeserializeObject<", src);
        Assert.Contains("FileShare.ReadWrite | FileShare.Delete", src);
    }

    [Fact] // [AC-cue-queue-blend-it-1]
    public void Parse_DateWithoutZoneIsUtc()
    {
        var q = CueQueueFile.Parse("""{"SavedQueues":[{"Name":"A","SavedUtc":"2026-12-12T18:54:24","Items":[]}]}""");
        Assert.Equal(new DateTime(2026, 12, 12, 18, 54, 24, DateTimeKind.Utc), q[0].SavedUtc);
        Assert.Equal(DateTimeKind.Utc, q[0].SavedUtc!.Value.Kind);
    }
}
