// An element's data, read in every way the library offers: the right bytes wherever the stream stands, and nothing that is not in the stream.

using NUnit.Framework;
using SpawnDev.EBML;
using SpawnDev.EBML.Elements;
using SpawnDev.EBML.ElementTypes;
using SpawnDev.EBML.Schemas;

namespace SpawnDev.EBML.Tests;

[TestFixture]
public class EBMLElementDataTests
{
    private const string WebMPath = "TestData/Big_Buck_Bunny_180 10s.webm";

    /// <summary>A WebM header, and a Segment (of unknown size, as a live recording has) with what the test puts there.</summary>
    static byte[] WebM(params byte[][] segment)
    {
        byte[] header = [0x42, 0x82, 0x84, (byte)'w', (byte)'e', (byte)'b', (byte)'m'];      // DocType
        return [0x1A, 0x45, 0xDF, 0xA3, (byte)(0x80 | header.Length), .. header, 0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. segment.SelectMany(b => b)];
    }

    /// <summary>An element that names <paramref name="claims"/> bytes and has <paramref name="data"/>.</summary>
    static byte[] Element(byte[] id, long claims, params byte[] data) => [.. id, 0x01, .. BitConverter.GetBytes(claims).Take(7).Reverse(), .. data];

    static readonly byte[] Void = [0xEC], Crc = [0xBF], MuxingApp = [0x4D, 0x80], Tracks = [0x16, 0x54, 0xAE, 0x6B], Info = [0x15, 0x49, 0xA9, 0x66], SegmentUUID = [0x73, 0xA4], TimestampScale = [0x2A, 0xD7, 0xB1];

    [Test]
    public void ElementDataToBytes_ReturnsTheElementsOwnBytes_WhereverTheStreamStands()
    {
        var file = File.ReadAllBytes(WebMPath); using var stream = new MemoryStream(file);
        var doc = new EBMLParser().ParseDocument(stream)!; int seen = 0;
        foreach (var e in doc.Find<MasterElement>("/Segment/SeekHead/Seek").Select(s => s.First<BinaryElement>("SeekID")!))
        {
            var want = file.AsSpan((int)e.DataOffset, (int)e.DataSize).ToArray();
            foreach (long at in new[] { 0, e.DataOffset, file.Length }) { e.Stream.Position = at; Assert.That(e.ElementDataToBytes(), Is.EqualTo(want), $"{e.InstancePath}, the stream at {at}"); }
            using var copy = new MemoryStream(); e.Data.CopyTo(copy); Assert.That(copy.ToArray(), Is.EqualTo(want), e.InstancePath);
            e.Stream.Position = 0; Assert.That(e.DataString, Does.StartWith("0x" + Convert.ToHexString(want.AsSpan(0, Math.Min(8, want.Length)))), e.InstancePath);
            seen++;
        }
        Assert.That(seen, Is.GreaterThan(1), "the file has such elements");
    }

    [Test]
    public void AnElementOfUnknownSize_StillReads()
    {
        using var stream = new MemoryStream(WebM(Element(Info, 14, Element(TimestampScale, 3, 0x0F, 0x42, 0x40))));
        var doc = new EBMLParser().ParseDocument(stream)!; Assert.That(doc.First<UintElement>("/Segment/Info/TimestampScale")!.Data, Is.EqualTo(1_000_000));
        var segment = doc.First<MasterElement>("/Segment")!; Assert.That(segment.ElementToDataSlice().Length, Is.EqualTo(stream.Length - segment.DataOffset)); Assert.That(segment.ElementDataToBytes(), Has.Length.EqualTo((int)segment.DataSize));
    }

    /// <summary>A header can name any size. Nothing is allocated for bytes that are not there, and a caller who allocates by a Length is not led there either.</summary>
    [TestCase(1_000_000_000L)] [TestCase(int.MaxValue + 1L)] [TestCase((1L << 56) - 2)] [TestCase(5L)]
    public void AnElementThatNamesMoreThanThereIs_IsRefusedBeforeMemoryIsTaken(long claims)
    {
        foreach (var (id, path) in new[] { (Void, "/Segment/Void"), (Crc, "/Segment/CRC-32"), (MuxingApp, "/Segment/Info/MuxingApp"), (SegmentUUID, "/Segment/Info/SegmentUUID") })
        {
            var element = Element(id, claims, 1, 2, 3, 4); using var stream = new MemoryStream(path.Contains("/Info/") ? WebM(Element(Info, element.Length, element)) : WebM(element));
            var doc = new EBMLParser().ParseDocument(stream)!; var e = doc.Find(path).FirstOrDefault(); Assert.That(e, Is.Not.Null, path); Assert.That(e!.DataSize, Is.EqualTo(claims), path);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Throws<InvalidDataException>(() => e.ElementDataToBytes(), path); Assert.Throws<InvalidDataException>(() => e.ElementToDataSlice(), path); Assert.Throws<InvalidDataException>(() => e.ElementToSlice(), path);
            if (e is BinaryElement binary) Assert.Throws<InvalidDataException>(() => _ = binary.Data, path);
            if (e is CRC32Element crc) Assert.Throws<InvalidDataException>(() => _ = crc.Data, path);
            if (e is not StringElement and not CRC32Element) Assert.That(e.DataString, Is.Not.Null, path);
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(4 << 20), path);
        }
    }

    [Test]
    public void AnElementThatEndsWithTheStream_IsRead()
    {
        using var stream = new MemoryStream(WebM(Element(Void, 4, 1, 2, 3, 4))); var doc = new EBMLParser().ParseDocument(stream)!;
        var e = doc.First<BinaryElement>("/Segment/Void")!; Assert.That(e.ElementDataToBytes(), Is.EqualTo(new byte[] { 1, 2, 3, 4 })); Assert.That(e.Data.Length, Is.EqualTo(4)); Assert.That(doc.ElementDataToBytes(), Has.Length.EqualTo((int)stream.Length));
    }

    class MySegment(EBMLDocument document, ElementStreamInfo info) : Matroska.Segment(document, info) { }

    [Test]
    public void AnApplicationsOwnElementType_IsUsedForItsDocTypeOnly()
    {
        var parser = new EBMLParser(); parser.SetElementType<MySegment>("webm", "Segment"); parser.SetElementType<MySegment>("mine", "Segment");
        Assert.That(parser.GetElementType("master", "Segment", "webm"), Is.EqualTo(typeof(MySegment))); Assert.That(parser.GetElementType("master", "Segment", "matroska"), Is.EqualTo(typeof(Matroska.Segment))); Assert.That(parser.GetElementType("master", "Segment", "mine"), Is.EqualTo(typeof(MySegment)));
        using var stream = new MemoryStream(WebM(Element(Void, 1, 0))); Assert.That(parser.ParseDocument(stream)!.Find("/Segment").First(), Is.InstanceOf<MySegment>());
    }

    [Test]
    public void NothingIsWrittenToTheConsole_UnlessAskedFor()
    {
        var console = Console.Out; using var said = new StringWriter(); Console.SetOut(said);
        try { using var stream = File.OpenRead(WebMPath); var doc = new EBMLParser().ParseDocument(stream)!; _ = doc.First<UintElement>("/Segment/Info/TimestampScale")!.Data; foreach (var e in doc.Find("/Segment/Tracks/TrackEntry/")) _ = e.DataString; }
        finally { Console.SetOut(console); }
        Assert.That(said.ToString(), Is.Empty);
    }

    /// <summary>A file that is still being downloaded, or was cut off: everything that is there can be found and read, and the block that is not all there says so.</summary>
    [TestCase(0.25)] [TestCase(0.5)] [TestCase(0.9)] [TestCase(0.999)]
    public void AFileThatWasCutOff_IsReadAsFarAsItGoes(double part)
    {
        var whole = File.ReadAllBytes(WebMPath); var file = whole[..(int)(whole.Length * part)]; using var stream = new MemoryStream(file); var doc = new EBMLParser().ParseDocument(stream)!;
        Assert.That(doc.First<UintElement>("/Segment/Info/TimestampScale")!.Data, Is.EqualTo(1_000_000)); int good = 0, cut = 0;
        foreach (var cluster in doc.Find<MasterElement>("/Segment/Cluster"))
            foreach (var block in cluster.Find("SimpleBlock"))
            {
                Assert.That(cut, Is.Zero, "only the last one can be cut");
                if (block.DataOffset + block.DataSize <= file.Length) { Assert.That(block.ElementDataToBytes(), Is.EqualTo(whole.AsSpan((int)block.DataOffset, (int)block.DataSize).ToArray())); good++; }
                else { Assert.Throws<InvalidDataException>(() => block.ElementDataToBytes()); cut++; }
            }
        Assert.That(good, Is.GreaterThan(10)); TestContext.Out.WriteLine($"{good} blocks whole, {cut} cut");
    }
}
