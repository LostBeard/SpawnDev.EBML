// What points to a place in the file (SeekHead, Cues) and what checks its content (CRC-32) has to be right after an edit, too.
// The files are read here with a reader of the test's own, so that the library does not check itself.

using NUnit.Framework;
using SpawnDev.EBML;
using SpawnDev.EBML.Elements;
using SpawnDev.EBML.Engines;
using SpawnDev.EBML.Schemas;

namespace SpawnDev.EBML.Tests;

[TestFixture]
public class EBMLIndexAfterEditTests
{
    private const string WebMPath = "TestData/Big_Buck_Bunny_180 10s.webm";
    const uint SeekHead = 0x114D9B74, Seek = 0x4DBB, SeekID = 0x53AB, SeekPosition = 0x53AC, Info = 0x1549A966, Title = 0x7BA9, TimestampScale = 0x2AD7B1, Tracks = 0x1654AE6B, Tags = 0x1254C367,
        Cluster = 0x1F43B675, Timestamp = 0xE7, Position = 0xA7, PrevSize = 0xAB, SimpleBlock = 0xA3, Cues = 0x1C53BB6B, CuePoint = 0xBB, CueTime = 0xB3, CueTrackPositions = 0xB7, CueTrack = 0xF7,
        CueClusterPosition = 0xF1, CueRelativePosition = 0xF0, Void = 0xEC, Crc32 = 0xBF, Segment = 0x18538067, Header = 0x1A45DFA3, DocType = 0x4282;

    // ---- writing a file ----
    static byte[] Bytes(ulong v, int width = 0) { var b = BitConverter.GetBytes(v).Reverse().SkipWhile(x => x == 0).ToArray(); return [.. new byte[Math.Max(0, Math.Max(width, 1) - b.Length)], .. b]; }
    static byte[] E(uint id, params byte[][] data) { var d = data.SelectMany(x => x).ToArray(); return [.. Bytes(id), 0x01, .. BitConverter.GetBytes((long)d.Length).Take(7).Reverse(), .. d]; }
    static byte[] WithCrc(uint id, params byte[][] data) { var d = data.SelectMany(x => x).ToArray(); return E(id, [0xBF, 0x84, .. BitConverter.GetBytes(Crc(d))], d); }
    static uint Crc(ReadOnlySpan<byte> d) { uint c = ~0u; foreach (var b in d) { c ^= b; for (int k = 0; k < 8; k++) c = (c >> 1) ^ (0xEDB88320u & (uint)-(int)(c & 1)); } return ~c; }

    /// <summary>
    /// A film: SeekHead, Info, Tracks, clusters (each with its own time, and two blocks), Cues, a second SeekHead that names the first cluster, as issue #4's file has.
    /// Positions are written in <paramref name="width"/> bytes, or in as few as they need (0).
    /// </summary>
    static byte[] Film(int clusters = 5, int width = 8, bool crc = false, bool positions = false, int blockSize = 40, bool seekHead = true)
    {
        Func<uint, byte[][], byte[]> master = crc ? WithCrc : E; var at = new Dictionary<string, ulong>(); byte[] segment = [];
        for (int round = 0; round < 6; round++)      // the positions depend on how long they are themselves
        {
            ulong P(string name) => at.GetValueOrDefault(name); var ms = new MemoryStream(); var now = new Dictionary<string, ulong>();
            void Put(string name, byte[] element) { now[name] = (ulong)ms.Length; ms.Write(element); }
            byte[] To(uint id, string name) => E(Seek, E(SeekID, Bytes(id)), E(SeekPosition, Bytes(P(name), width)));
            if (seekHead) Put("head", master(SeekHead, [To(Info, "info"), To(Tracks, "tracks"), To(Cues, "cues"), To(SeekHead, "head2")]));
            Put("info", master(Info, [E(TimestampScale, Bytes(1_000_000))])); Put("tracks", master(Tracks, []));
            for (int c = 0; c < clusters; c++)
                Put("c" + c, E(Cluster, [E(Timestamp, Bytes((ulong)c * 1000)), .. positions ? new[] { E(Position, Bytes(P("c" + c), width)), E(PrevSize, Bytes(c == 0 ? 0 : P("c" + c) - P("c" + (c - 1)), width)) } : [],
                    E(SimpleBlock, [0x81, 0, 0, 0x80], new byte[blockSize]), E(SimpleBlock, [0x81, 0, 1, 0x80], new byte[blockSize])]));
            // each cue names its cluster and the second block in it
            Put("cues", master(Cues, Enumerable.Range(0, clusters).Select(c => E(CuePoint, E(CueTime, Bytes((ulong)c * 1000)), E(CueTrackPositions, E(CueTrack, [1]), E(CueClusterPosition, Bytes(P("c" + c), width)),
                E(CueRelativePosition, Bytes((ulong)(E(Timestamp, Bytes((ulong)c * 1000)).Length + (positions ? E(Position, Bytes(P("c" + c), width)).Length + E(PrevSize, Bytes(c == 0 ? 0 : P("c" + c) - P("c" + (c - 1)), width)).Length : 0) + 9 + 4 + blockSize)))))).ToArray()));
            if (seekHead) Put("head2", master(SeekHead, [To(Cluster, "c0")]));
            segment = ms.ToArray(); if (now.All(x => at.TryGetValue(x.Key, out var o) && o == x.Value)) break; at = now;
        }
        return [.. E(Header, E(DocType, "matroska"u8.ToArray())), .. E(Segment, segment)];
    }

    // ---- reading a file, without the library ----
    record El(uint Id, int At, int Data, int Size, int SizeWidth) { public int End => Data + Size; }
    static ulong Num(byte[] b, El e) { ulong v = 0; for (int i = e.Data; i < e.End; i++) v = v << 8 | b[i]; return v; }
    static List<El> Kids(byte[] b, int from, int to)
    {
        var l = new List<El>();
        for (int i = from; i < to;)
        {
            int at = i, n = System.Numerics.BitOperations.LeadingZeroCount((uint)b[i]) - 23; uint id = 0; for (int k = 0; k < n; k++) id = id << 8 | b[i++];
            int m = System.Numerics.BitOperations.LeadingZeroCount((uint)b[i]) - 23; ulong s = (ulong)(b[i++] & (0xFF >> m)), all = (ulong)(0xFF >> m); for (int k = 1; k < m; k++) { s = s << 8 | b[i++]; all = all << 8 | 0xFF; }
            int size = s == all ? to - i : checked((int)s); Assert.That(i + size, Is.LessThanOrEqualTo(to), $"element {id:X} at {at} ends inside of its parent"); l.Add(new(id, at, i, size, m)); i += size;
        }
        return l;
    }
    static List<El> Kids(byte[] b, El e) => Kids(b, e.Data, e.End);

    record Read(List<(uint Id, ulong At)> Index, List<(ulong Time, ulong ClusterTime)> Jumps, List<uint> Top, int Checksums);

    /// <summary>Reads the file and asserts that all that points somewhere points to the right thing, and that every checksum is right.</summary>
    static Read Check(byte[] b, int namedBlock = 1)
    {
        var top = Kids(b, 0, b.Length); var segment = top.Single(e => e.Id == Segment); var kids = Kids(b, segment); var index = new List<(uint, ulong)>(); var jumps = new List<(ulong, ulong)>(); int sums = 0; El? before = null;
        El At(ulong p) => kids.SingleOrDefault(k => (ulong)(k.At - segment.Data) == p) ?? throw new AssertionException($"nothing begins at {p}; there are {string.Join(", ", kids.Select(k => $"{k.Id:X}@{k.At - segment.Data}"))}");
        void Sums(El e) { var c = Kids(b, e); if (c.FirstOrDefault() is { Id: Crc32 } s) { sums++; Assert.That(BitConverter.ToUInt32(b, s.Data), Is.EqualTo(Crc(b.AsSpan(s.End, e.End - s.End))), $"CRC-32 of {e.Id:X}"); } }
        foreach (var e in kids)
        {
            if (e.Id is not Void) Sums(e);
            if (e.Id == SeekHead) foreach (var s in Kids(b, e).Where(k => k.Id == Seek))
                {
                    var f = Kids(b, s); var id = (uint)Num(b, f.Single(k => k.Id == SeekID)); var p = Num(b, f.Single(k => k.Id == SeekPosition)); Assert.That(At(p).Id, Is.EqualTo(id), $"SeekHead says {id:X} is at {p}"); index.Add((id, p));
                }
            if (e.Id == Cues) foreach (var c in Kids(b, e).Where(k => k.Id == CuePoint))
                {
                    var f = Kids(b, c); var time = Num(b, f.Single(k => k.Id == CueTime)); Assert.That(f.Any(k => k.Id == CueTrackPositions), "a cue with a place");
                    foreach (var t in f.Where(k => k.Id == CueTrackPositions))
                    {
                        var g = Kids(b, t); var cluster = At(Num(b, g.Single(k => k.Id == CueClusterPosition))); Assert.That(cluster.Id, Is.EqualTo(Cluster)); var inside = Kids(b, cluster); jumps.Add((time, Num(b, inside.Single(k => k.Id == Timestamp))));
                        if (g.SingleOrDefault(k => k.Id == CueRelativePosition) is { } r) { var block = inside.SingleOrDefault(k => (ulong)(k.At - cluster.Data) == Num(b, r)); Assert.That(block?.Id, Is.EqualTo(SimpleBlock), $"cue of {time}: a block begins at {Num(b, r)} of the cluster"); if (namedBlock >= 0) Assert.That(b[block!.Data + 2], Is.EqualTo(namedBlock), "and it is the block it named before"); }
                    }
                }
            if (e.Id == Cluster) foreach (var k in Kids(b, e)) { if (k.Id == Position) Assert.That(Num(b, k), Is.EqualTo((ulong)(e.At - segment.Data)), "Position of a cluster"); if (k.Id == PrevSize) Assert.That(Num(b, k), Is.EqualTo((ulong)(before?.Id == Cluster ? before.End - before.At : 0)), "PrevSize of a cluster"); }
            before = e;
        }
        return new(index, jumps, kids.Select(k => k.Id).ToList(), sums);
    }

    static EBMLDocument Open(byte[] file) => new EBMLParser().ParseDocument(new MemoryStream(file))!;
    static byte[] Save(EBMLDocument doc) { var ms = new MemoryStream(); doc.CopyTo(ms); return ms.ToArray(); }
    static MasterElement At(EBMLDocument doc, string path) => doc.First<MasterElement>(path)!;
    const string Long = "A title that was not there before, long enough to move everything that comes behind it";

    [Test]
    public void TheTestsOwnFiles_AreRight([Values(0, 2, 8)] int width, [Values] bool crc, [Values] bool positions)
    {
        var r = Check(Film(width: width, crc: crc, positions: positions)); Assert.That(r.Index, Has.Count.EqualTo(5)); Assert.That(r.Jumps, Has.Count.EqualTo(5)); Assert.That(r.Jumps.All(j => j.Time == j.ClusterTime)); Assert.That(r.Checksums, Is.EqualTo(crc ? 5 : 0));
    }

    [Test]
    public void AFileThatIsOnlyRead_StaysAsItIs() { var file = Film(crc: true); var doc = Open(file); foreach (var e in At(doc, "/Segment").Children) _ = e.DataString; Assert.That(Save(doc), Is.EqualTo(file)); }

    [Test]
    public void ARealFile_WithATitle()
    {
        var file = File.ReadAllBytes(WebMPath); var was = Check(file, -1); var doc = Open(file); At(doc, "/Segment/Info").AddString("Title", Long); var now = Check(Save(doc), -1);
        Assert.That(now.Index.Select(x => x.Id), Is.EqualTo(was.Index.Select(x => x.Id))); Assert.That(now.Jumps, Is.EqualTo(was.Jumps)); Assert.That(now.Jumps, Is.Not.Empty);
    }

    [Test]
    public void ATitle_MovesEverythingBehindIt([Values(0, 2, 8)] int width, [Values] bool crc, [Values] bool positions)
    {
        var file = Film(width: width, crc: crc, positions: positions); var was = Check(file); var doc = Open(file); var title = At(doc, "/Segment/Info").AddString("Title", Long); var now = Check(Save(doc));
        Assert.That(now.Index.Select(x => x.Id), Is.EqualTo(was.Index.Select(x => x.Id))); Assert.That(now.Jumps, Is.EqualTo(was.Jumps)); Assert.That(now.Checksums, Is.EqualTo(was.Checksums)); Assert.That(title.Data, Is.EqualTo(Long));
        title.Data = "short"; Check(Save(doc)); title.Remove(); now = Check(Save(doc)); Assert.That(now.Jumps, Is.EqualTo(was.Jumps));
    }

    [Test]
    public void PositionsThatNeedMoreBytes_GetThem([Values(60, 64, 65, 66, 67, 70, 300)] int more)
    {
        // positions just below 256 and 65,536 in as few bytes as they need: when they grow, the SeekHead grows, and moves everything once more
        foreach (var blockSize in new[] { 40, 6500 }) { var doc = Open(Film(width: 0, blockSize: blockSize)); At(doc, "/Segment/Info").AddString("Title", new string('x', more)); Assert.That(Check(Save(doc)).Jumps, Has.Count.EqualTo(5)); }
    }

    [Test]
    public void ARemovedCluster_TakesItsCueAlong([Range(0, 4)] int which, [Values] bool positions)
    {
        // the clusters are all of one size: which of them went cannot be seen from the sizes
        var doc = Open(Film(positions: positions)); At(doc, "/Segment").Children.Where(e => e.Name == "Cluster").ElementAt(which).Remove(); var r = Check(Save(doc));
        Assert.That(r.Jumps.Select(j => j.Time), Is.EqualTo(Enumerable.Range(0, 5).Where(c => c != which).Select(c => (ulong)c * 1000))); Assert.That(r.Jumps.All(j => j.Time == j.ClusterTime), string.Join(" ", r.Jumps));
        Assert.That(r.Index.Count(x => x.Id == Cluster), Is.EqualTo(which == 0 ? 0 : 1), "the second SeekHead named the first cluster");
    }

    [Test]
    public void ARemovedBlock_LeavesTheCueAtItsBlock()
    {
        var doc = Open(Film()); var cluster = At(doc, "/Segment").Children.OfType<MasterElement>().Where(e => e.Name == "Cluster").ElementAt(2); cluster.Children.First(e => e.Name == "SimpleBlock").Remove();
        var r = Check(Save(doc)); Assert.That(r.Jumps, Has.Count.EqualTo(5)); Assert.That(r.Jumps.All(j => j.Time == j.ClusterTime));
    }

    [Test]
    public void ARemovedElement_LeavesTheIndex()
    {
        var doc = Open(Film(crc: true)); At(doc, "/Segment/Cues").Remove(); var r = Check(Save(doc)); Assert.That(r.Top, Does.Not.Contain(Cues)); Assert.That(r.Index.Select(x => x.Id), Is.EqualTo(new[] { Info, Tracks, SeekHead, Cluster }));
    }

    [Test]
    public void ANewElement_GetsAnEntry()      // issue #5
    {
        var doc = Open(Film(crc: true)); At(doc, "/Segment").AddMaster("Tags"); var r = Check(Save(doc)); Assert.That(r.Index.Count(x => x.Id == Tags), Is.EqualTo(1)); Assert.That(r.Jumps, Has.Count.EqualTo(5));
        doc = Open(Film()); doc.GetEngine<MatroskaEngine>()!.AutoPopulateSeekDefaultTargets = false; At(doc, "/Segment").AddMaster("Tags"); Assert.That(Check(Save(doc)).Index.Count(x => x.Id == Tags), Is.Zero);
    }

    [Test]
    public void ANewSeekHead_IsFilled_AndNoneIsMadeUnasked()
    {
        var doc = Open(Film(seekHead: false)); At(doc, "/Segment/Info").AddString("Title", Long); Assert.That(Check(Save(doc)).Top, Does.Not.Contain(SeekHead));
        At(doc, "/Segment").AddMaster("SeekHead", 0); var r = Check(Save(doc)); Assert.That(r.Top[0], Is.EqualTo(SeekHead)); Assert.That(r.Index.Select(x => x.Id), Is.EquivalentTo(new[] { Info, Tracks, Cues }));
    }

    [Test]
    public void SizesKeepTheirWidth()      // issue #4: a file whose sizes have eight bytes keeps them
    {
        var doc = Open(Film()); At(doc, "/Segment/Info").AddString("Title", Long); var b = Save(doc); var segment = Kids(b, 0, b.Length).Single(e => e.Id == Segment); Assert.That(segment.SizeWidth, Is.EqualTo(8)); Assert.That(Kids(b, segment).Select(e => e.SizeWidth), Is.All.EqualTo(8));
    }

    [Test]
    public void OneUndo_TakesTheEditAndTheIndexBack()
    {
        var file = Film(width: 0, crc: true); var doc = Open(file); var info = At(doc, "/Segment/Info"); info.First<UintElement>("TimestampScale")!.Data = 0x0102030405; var edited = Save(doc); Check(edited); Assert.That(edited, Is.Not.EqualTo(file));
        Assert.That(doc.Undo()); Assert.That(Save(doc), Is.EqualTo(file)); Assert.That(doc.Redo()); Assert.That(Save(doc), Is.EqualTo(edited)); Assert.That(doc.Undo());
        At(doc, "/Segment/Info").AddString("Title", Long); Check(Save(doc));      // and after an undo it goes on from there
    }

    [Test]
    public void WithTheEnginesOff_NothingIsTouched_UntilTheyAreOn()
    {
        var file = Film(crc: true); var doc = Open(file); doc.DisableDocumentEngines(); At(doc, "/Segment/Info").AddString("Title", Long); At(doc, "/Segment/Info").AddString("MuxingApp", "x"); Assert.That(doc.DocumentEnginesEnabled, Is.False, "an edit does not turn them on");
        At(doc, "/Segment").Children.Where(e => e.Name == "Cluster").ElementAt(3).Remove(); Assert.That(() => Check(Save(doc)), Throws.InstanceOf<AssertionException>());
        doc.EnableDocumentEngines(); var r = Check(Save(doc)); Assert.That(r.Jumps.Select(j => j.Time), Is.EqualTo(new ulong[] { 0, 1000, 2000, 4000 })); Assert.That(r.Jumps.All(j => j.Time == j.ClusterTime));
    }

    [Test]
    public void AFailedEdit_LeavesTheEnginesOn() { var doc = Open(Film()); Assert.That(() => At(doc, "/Segment").Add("NoSuchElement"), Throws.Exception); At(doc, "/Segment/Info").AddString("Title", Long); Check(Save(doc)); }

    [Test]
    public void AnEmptiedElement_SaysSo()
    {
        var doc = Open(Film()); var title = At(doc, "/Segment/Info").AddString("Title", Long); title.Data = ""; var b = Save(doc); Check(b); var info = Kids(b, Kids(b, 0, b.Length).Single(e => e.Id == Segment)).Single(e => e.Id == Info);
        Assert.That(Kids(b, info).Single(e => e.Id == Title).Size, Is.Zero);
        doc = Open(Film()); At(doc, "/Segment/Info").DeleteData(); b = Save(doc); Check(b); Assert.That(Kids(b, Kids(b, 0, b.Length).Single(e => e.Id == Segment)).Single(e => e.Id == Info).Size, Is.Zero);
    }

    [Test]
    public void AnElementThatIsHeld_IsStillTheSameOne_AfterOtherEdits([Values(0, 8)] int width)
    {
        // all of these are found and read first, and used after something before them grew, shrank, or was undone
        var file = Film(width: width, crc: true); var doc = Open(file); var info = At(doc, "/Segment/Info"); var tracks = At(doc, "/Segment/Tracks"); var time = doc.First<UintElement>("/Segment/Cues/CuePoint,3/CueTime")!; var third = doc.First<UintElement>("/Segment/Cluster,3/Timestamp")!;
        void Same(string when) { Assert.That(time.Data, Is.EqualTo(3000), when); Assert.That(third.Data, Is.EqualTo(3000), when); Assert.That(tracks.Name, Is.EqualTo("Tracks")); Check(Save(doc)); }
        Same("at first"); var title = info.AddString("Title", Long); Same("after a title"); Assert.That(title.Data, Is.EqualTo(Long)); title.Data = "short"; Same("after a shorter title"); Assert.That(title.Data, Is.EqualTo("short"));
        Assert.That(doc.Undo()); Same("after an undo"); Assert.That(title.Data, Is.EqualTo(Long)); Assert.That(doc.Undo()); Same("after two"); Assert.That(Save(doc), Is.EqualTo(file)); Assert.That(doc.Redo()); Same("after a redo");
        tracks.AddMaster("TrackEntry"); Same("after an edit through a held element"); third.Data = 3001; time.Data = 3001; Assert.That(Check(Save(doc)).Jumps[3], Is.EqualTo((3001ul, 3001ul)));
    }

    [Test]
    public void ManyEditsInAnyOrder([Range(1, 24)] int seed)
    {
        var random = new Random(seed); var file = Film(clusters: 6, width: random.Next(3) * 4, crc: random.Next(2) == 0, positions: random.Next(2) == 0, blockSize: random.Next(2) == 0 ? 20 : 3000); var doc = Open(file); var log = new List<string>(); var states = new List<byte[]> { file };
        for (int step = 0; step < 25; step++)
        {
            var segment = At(doc, "/Segment"); var clusters = segment.Children.OfType<MasterElement>().Where(e => e.Name == "Cluster").ToList(); var kids = segment.Children.ToList(); MasterElement Any() => clusters[random.Next(clusters.Count)];
            int what = random.Next(9); if (clusters.Count < 2 && what is 2 or 3) what = 0; log.Add($"{what}");
            try
            {
                if (what == 0) At(doc, "/Segment/Info").AddString("Title", new string('t', random.Next(300)), random.Next(3));
                else if (what == 1) { var info = At(doc, "/Segment/Info"); if (info.First<StringElement>("Title") is { } title) title.Data = new string('u', random.Next(200)); }
                else if (what == 2) Any().Remove();
                else if (what == 3) { var c = Any(); if (c.Children.FirstOrDefault(e => e.Name == "SimpleBlock") is { } block && c.Children.Count(e => e.Name == "SimpleBlock") > 1) block.Remove(); }
                else if (what == 4) segment.AddMaster("Tags", random.Next(1, kids.Count));
                else if (what == 5) segment.AddBinary("Void", new byte[random.Next(150)], random.Next(1, kids.Count));
                else if (what == 6) { if (kids.Where(e => e.Name is "Void" or "Tags").ToList() is { Count: > 0 } l) l[random.Next(l.Count)].Remove(); }
                else if (what == 7) { doc.DisableDocumentEngines(); At(doc, "/Segment/Info").AddString("MuxingApp", "m"); if (clusters.Count > 2) clusters[1].Remove(); segment.AddMaster("Tags", 2); doc.EnableDocumentEngines(); }
                else if (doc.CanUndo && random.Next(2) == 0) { doc.Undo(); Assert.That(states.Any(s => s.AsSpan().SequenceEqual(Save(doc))), "an undo goes to a state that was there"); }
                var now = Save(doc); var r = Check(now); states.Add(now); Assert.That(r.Jumps.All(j => j.Time == j.ClusterTime)); Assert.That(new EBMLParser().ParseDocument(new MemoryStream(now))!.First<MasterElement>("/Segment")!.Children.Count(), Is.EqualTo(r.Top.Count));
            }
            catch (Exception e) { Assert.Fail($"seed {seed}, edits {string.Join(" ", log)}: {e.GetType().Name} {e.Message}\n{e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("SpawnDev.EBML."))}"); }
        }
    }

    [Test]
    public void AnEditInADamagedFile_DoesNotThrowInTheEngines([Range(1, 12)] int seed)
    {
        var random = new Random(seed); int edits = 0;
        for (int round = 0; round < 40; round++)
        {
            var file = Film(clusters: 3, width: random.Next(3) * 4, crc: true, positions: true); int info = file.AsSpan().IndexOf(Bytes(Info).AsSpan()); info = file.AsSpan(info + 4).IndexOf(Bytes(Info).AsSpan()) + info + 4;      // the second is the element, the first its entry
            for (int k = 0; k < 4; k++) { int at = random.Next(2) == 0 ? random.Next(40, info) : random.Next(info + 40, file.Length); file[at] = (byte)random.Next(256); }
            if (random.Next(3) == 0) file = file[..random.Next(info + 60, file.Length)];
            var doc = Open(file); if (doc.First<MasterElement>("/Segment/Info") is not { } element) continue;
            doc.DisableDocumentEngines(); try { element.AddString("Title", Long); } catch { continue; }      // the edit itself may be impossible
            Assert.DoesNotThrow(() => doc.EnableDocumentEngines(), $"seed {seed}, round {round}"); edits++; Assert.DoesNotThrow(() => Save(doc));
        }
        Assert.That(edits, Is.GreaterThan(5));
    }

    [Test]
    public void AFileFromScratch()
    {
        var doc = new EBMLDocument("matroska"); var segment = doc.AddMaster("Segment"); segment.AddMaster("SeekHead"); segment.AddMaster("Info").AddString("Title", Long); segment.AddMaster("Tracks"); segment.AddMaster("Tags");
        Assert.That(Check(Save(doc)).Index.Select(x => x.Id), Is.EqualTo(new[] { Info, Tracks, Tags }));
    }

    [Test]
    public void ALongFilm_IsEditedQuickly()
    {
        var doc = Open(Film(clusters: 3000, positions: true)); var info = At(doc, "/Segment/Info"); var t = System.Diagnostics.Stopwatch.StartNew(); info.AddString("Title", Long); t.Stop(); var r = Check(Save(doc)); Assert.That(r.Jumps, Has.Count.EqualTo(3000));
        TestContext.Out.WriteLine($"a title in a film of 3,000 clusters: {t.ElapsedMilliseconds} ms"); Assert.That(t.Elapsed.TotalSeconds, Is.LessThan(5));
    }
}
