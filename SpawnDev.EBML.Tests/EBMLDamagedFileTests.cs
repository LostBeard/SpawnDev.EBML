// Files that end anywhere, or have any byte changed: a walk through them comes to an end, in a number of reads that fits the size of the file, and what is whole is found.

using NUnit.Framework;
using SpawnDev.EBML;
using SpawnDev.EBML.Elements;
using SpawnDev.EBML.Extensions;
using SpawnDev.EBML.Schemas;

namespace SpawnDev.EBML.Tests;

[TestFixture]
public class EBMLDamagedFileTests
{
    /// <summary>Counts reads, and refuses all of them once there were more than a walk can need: going round is noticed at once, not when the memory is full.</summary>
    sealed class CountingStream(byte[] data, int most) : MemoryStream(data)
    {
        public int Reads; public bool TooMany => Reads > most;
        void Count() { if (++Reads > most) throw new WentRoundException(); }
        public override int Read(byte[] buffer, int offset, int count) { Count(); return base.Read(buffer, offset, count); }
        public override int Read(Span<byte> buffer) { Count(); return base.Read(buffer); }
        public override int ReadByte() { Count(); return base.ReadByte(); }
    }
    sealed class WentRoundException : Exception { }

    /// <summary>An element with its size in 8 bytes, or the size that means "not known".</summary>
    static byte[] E(uint id, bool unknown, params byte[][] content)
    {
        var data = content.SelectMany(c => c).ToArray(); var idBytes = BitConverter.GetBytes(id).Reverse().SkipWhile(b => b == 0).ToArray();
        return [.. idBytes, 0x01, .. unknown ? [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF] : BitConverter.GetBytes((long)data.Length).Take(7).Reverse(), .. data];
    }

    /// <summary>A small WebM: Tracks and three Clusters, each with a Timestamp, a SimpleBlock, a BlockGroup and another SimpleBlock.</summary>
    static byte[] WebM(bool unknown)
    {
        byte[] Block(byte n) => [0x81, 0, n, 0x80, n, n, n]; byte[] Cluster(byte n) => E(0x1F43B675, unknown, E(0xE7, false, [n]), E(0xA3, false, Block(n)), E(0xA0, false, E(0xA1, false, Block((byte)(n + 1))), E(0x9B, false, [5]), E(0xFB, false, [0xFE])), E(0xA3, false, Block((byte)(n + 2))));
        return [.. E(0x1A45DFA3, false, E(0x4282, false, "webm"u8.ToArray())), .. E(0x18538067, unknown, E(0x1549A966, false, E(0x2AD7B1, false, [0x0F, 0x42, 0x40]), E(0x7BA9, false, "Größe"u8.ToArray()), E(0x4489, false, [0x44, 0x7A, 0, 0]), E(0x4461, false, [0, 0, 0, 0, 0, 0, 0, 9])), E(0x1654AE6B, false, E(0xAE, false, E(0xD7, false, [1]))), Cluster(10), Cluster(20), Cluster(30))];
    }

    /// <summary>Everything an application does with a file: what it finds, and what it reads. Damage is an answer, going round is not.</summary>
    static readonly EBMLParser Parser = new();      // reading the schemas takes longer than a walk
    static List<string> Walk(byte[] file, string what)
    {
        // a walk reads every header a few times, for each of the searches below
        using var stream = new CountingStream(file, 8000 + file.Length * 80); var found = new List<string>();
        try
        {
            var doc = Parser.ParseDocument(stream); if (doc == null) return found;
            void Try(Action read) { try { read(); } catch (InvalidDataException) { } }
            Try(() => doc.First<MasterElement>("/Segment/Tracks"));
            Try(() => { foreach (var cluster in doc.Find<MasterElement>("/Segment/Cluster")) foreach (var child in cluster.Children) { found.Add($"{child.InstancePath} {child.DataOffset} {child.DataSize}"); if (child is not MasterElement) Try(() => child.ElementDataToBytes()); } });
            void Values(MasterElement parent, int depth) { if (depth < 8) foreach (var e in parent.Children) if (e is MasterElement m) Values(m, depth + 1); else Try(() => _ = e.DataString); }
            Try(() => Values(doc, 0));
            Try(() => { foreach (var block in doc.Find("/Segment/Cluster/SimpleBlock")) Try(() => _ = block.DataString); });
            Try(() => { foreach (var block in doc.Find("/Segment/Cluster/BlockGroup/Block")) _ = block.InstancePath; });
            Try(() => { foreach (var _ in Parser.ParseDocuments(new CountingStream(file, 8000 + file.Length * 80))) { } });
        }
        catch (WentRoundException) { Assert.Fail($"{what}: the walk goes round ({stream.Reads} reads of {file.Length} bytes)"); }
        catch (InvalidDataException) { }
        Assert.That(stream.TooMany, Is.False, $"{what}: the walk goes round ({stream.Reads} reads of {file.Length} bytes)");
        return found;
    }

    [TestCase(false), TestCase(true)]
    public void AFileCutAtAnyByte_IsWalkedToItsEnd_AndWhatIsWholeIsFound(bool unknown)
    {
        var whole = WebM(unknown); var all = Walk(whole, "the whole file"); Assert.That(all, Has.Count.EqualTo(12));
        for (int cut = 0; cut < whole.Length; cut++)
        {
            var found = Walk(whole[..cut], $"cut at {cut} of {whole.Length}, sizes {(unknown ? "unknown" : "known")}");
            // every element that lies before the cut with all its bytes, in the same order; at most the last one found may be cut
            var there = all.TakeWhile(e => { var p = e.Split(' '); return long.Parse(p[1]) + long.Parse(p[2]) <= cut; }).ToList();
            Assert.That(found.Take(there.Count), Is.EqualTo(there), $"cut at {cut}"); Assert.That(found.Count, Is.LessThanOrEqualTo(there.Count + 1), $"cut at {cut}: {string.Join(", ", found.Skip(there.Count))}");
        }
    }

    [TestCase(false), TestCase(true)]
    public void AFileWithAnyByteChanged_IsWalkedToItsEnd(bool unknown)
    {
        var whole = WebM(unknown); var wrong = new Dictionary<string, string>();
        for (int at = 0; at < whole.Length; at++)
            foreach (byte value in new byte[] { 0x00, 0x01, 0x7F, 0x80, 0xFF, 0xA0, 0x1F, (byte)(whole[at] ^ 0x10) }) 
            {
                var file = (byte[])whole.Clone(); file[at] = value;
                try { Walk(file, $"byte {at} is {value:X2}"); }
                catch (Exception e) when (e is not AssertionException) { var where = e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(" at SpawnDev.EBML."))?.Trim(); wrong.TryAdd($"{e.GetType().Name} {where}", $"byte {at} is {value:X2}"); }
            }
        Assert.That(wrong.Select(w => $"{w.Value}: {w.Key}"), Is.Empty, "damage is answered with InvalidDataException, or with less than was there");
    }

    /// <summary>Elements of unknown size that no schema knows, each one in the one before: nothing says where one ends, and their names alone would fill the memory.</summary>
    [TestCase(new byte[] { 0x4F, 0x4F, 0xFF }), TestCase(new byte[] { 0xB6, 0xFF })]
    public void ElementsInElementsWithoutEnd_AreWalkedToAnEnd(byte[] element)
    {
        byte[] file = [.. E(0x1A45DFA3, false, E(0x4282, false, "webm"u8.ToArray())), 0x18, 0x53, 0x80, 0x67, 0xFF, 0x10, 0x43, 0xA7, 0x70, 0xFF, 0x45, 0xB9, 0xFF, .. Enumerable.Repeat(element, 1_500).SelectMany(b => b)];
        long before = GC.GetAllocatedBytesForCurrentThread(); Walk(file, "1,500 elements in each other"); Assert.That((GC.GetAllocatedBytesForCurrentThread() - before) >> 20, Is.LessThan(40), "MB");
    }

    /// <summary>The values an application reads and writes: signed numbers keep their sign, and one element is copied, not the rest of the file.</summary>
    [TestCase(0L), TestCase(-1L), TestCase(127L), TestCase(128L), TestCase(-128L), TestCase(-129L), TestCase(-40_000L), TestCase(long.MinValue), TestCase(long.MaxValue)]
    public void ASignedNumber_KeepsItsSign(long value)
    {
        static long Read(byte[] number) { using var s = new MemoryStream([.. E(0x1A45DFA3, false, E(0x4282, false, "webm"u8.ToArray())), .. E(0x18538067, false, E(0x1F43B675, false, E(0xA0, false, E(0xFB, false, number))))]); return new EBMLParser().ParseDocument(s)!.First<IntElement>("/Segment/Cluster/BlockGroup/ReferenceBlock")!.Data; }
        var bytes = EBMLConverter.ToIntBytes(value); Assert.That(Read(bytes), Is.EqualTo(value), Convert.ToHexString(bytes));
        // as other programs write it: two's complement, big endian, in as many bytes as they like
        for (int size = 8; size >= 1; size--) { if (size < 8 && value != value << (64 - 8 * size) >> (64 - 8 * size)) break; var theirs = BitConverter.GetBytes(value).Take(size).Reverse().ToArray(); Assert.That(Read(theirs), Is.EqualTo(value), Convert.ToHexString(theirs)); }
        Assert.Throws<InvalidDataException>(() => Read(new byte[9])); Assert.That(Read([]), Is.Zero);
    }

    [Test]
    public async Task CopyTo_CopiesTheElement_NotTheRestOfTheFile()
    {
        var file = WebM(false); using var stream = new MemoryStream(file); var doc = new EBMLParser().ParseDocument(stream)!;
        foreach (var e in new BaseElement[] { doc.First<MasterElement>("/Segment/Tracks")!, doc.First<MasterElement>("/Segment/Cluster")!, doc })
        {
            var want = file.AsSpan((int)e.Offset, (int)e.TotalSize).ToArray(); using var copy = new MemoryStream(); e.CopyTo(copy); Assert.That(copy.ToArray(), Is.EqualTo(want), e.InstancePath);
            using var later = new MemoryStream(); await e.CopyToAsync(later, default); Assert.That(later.ToArray(), Is.EqualTo(want), e.InstancePath);
        }
    }

    /// <summary>The DocType chooses the schema. One that names more bytes than its header has would take in its neighbours ("webm" and the first bytes of the Segment), and nothing behind it would be found.</summary>
    [Test]
    public void ADocTypeThatNamesMoreThanItsHeaderHas_IsRefused([Values(5, 6, 200, 1_000_000_000, (1L << 56) - 2)] long claims, [Values] bool unknownHeader)
    {
        byte[] Size(long n) => [0x01, .. BitConverter.GetBytes(n).Take(7).Reverse()]; byte[] type = [0x42, 0x82, .. Size(claims), .. "webm"u8];
        byte[] File(byte[] docType) => [0x1A, 0x45, 0xDF, 0xA3, .. unknownHeader ? [0xFF] : Size(docType.Length), .. docType, .. E(0x18538067, false, E(0x1654AE6B, false, E(0xAE, false, E(0xD7, false, [1]))))];
        // a header of unknown size ends where the file does: only what goes beyond that can be told
        if (!unknownHeader || claims > 256) { long before = GC.GetAllocatedBytesForCurrentThread(); Assert.Throws<InvalidDataException>(() => Parser.ParseDocument(new MemoryStream(File(type)))); Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20)); }
        var whole = Parser.ParseDocument(new MemoryStream(File(E(0x4282, false, "webm"u8.ToArray()))))!; Assert.That(whole.DocType, Is.EqualTo("webm")); Assert.That(whole.First<MasterElement>("/Segment/Tracks"), Is.Not.Null);
    }

    /// <summary>An element no schema knows is no damage: a program may write its own. It is listed with the others, and its bytes can be read.</summary>
    [Test]
    public void AnElementNobodyKnows_IsListed()
    {
        using var stream = new MemoryStream([.. E(0x1A45DFA3, false, E(0x4282, false, "webm"u8.ToArray())), .. E(0x18538067, false, E(0x1F43B675, false, E(0xE7, false, [1]), E(0x4F4F, false, [7, 8, 9]), E(0xA3, false, [0x81, 0, 0, 0x80])))]);
        var children = Parser.ParseDocument(stream)!.First<MasterElement>("/Segment/Cluster")!.Children.ToList();
        Assert.That(children.Select(c => c.Name), Is.EqualTo(new[] { "Timestamp", "0x4F4F", "SimpleBlock" })); Assert.That(children[1].ElementDataToBytes(), Is.EqualTo(new byte[] { 7, 8, 9 }));
    }

    /// <summary>The thorough ones, about half a minute each: before a release, dotnet test --filter Thorough.</summary>
    [Test, Explicit]
    public void Thorough_EveryValueInEveryByte([Values] bool unknown)
    {
        var whole = WebM(unknown); var wrong = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(); int walks = 0;
        Parallel.For(0, whole.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, at => { for (int value = 0; value < 256; value++) { var file = (byte[])whole.Clone(); file[at] = (byte)value; Judge(file, $"byte {at} is {value:X2}", wrong); Interlocked.Increment(ref walks); } });
        TestContext.Out.WriteLine($"{walks} files"); Assert.That(wrong.Select(w => $"{w.Value}: {w.Key}"), Is.Empty);
    }

    [Test, Explicit]
    public void Thorough_DamagedAtRandom([Values] bool unknown)
    {
        var whole = WebM(unknown); var wrong = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        Parallel.For(0, 60_000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, seed =>
        {
            var random = new Random(seed); var file = whole.ToList();
            for (int n = random.Next(1, 7); n > 0 && file.Count > 8; n--)
            {
                int at = random.Next(file.Count), length = Math.Min(random.Next(1, 20), file.Count - at);
                switch (random.Next(5)) { case 0: file[at] = (byte)random.Next(256); break; case 1: file.RemoveRange(at, length); break; case 2: file.InsertRange(at, file.GetRange(at, length)); break; case 3: file.InsertRange(at, whole.Skip(random.Next(whole.Length)).Take(length)); break; default: file.RemoveRange(at, random.Next(4) == 0 ? file.Count - at : length); break; }
            }
            Judge([.. file], $"seed {seed}", wrong);
        });
        Assert.That(wrong.Select(w => $"{w.Value}: {w.Key}"), Is.Empty);
    }

    [Test, Explicit]
    public void Thorough_ARealFilmCutAtAThousandPlaces()
    {
        var whole = File.ReadAllBytes("TestData/Big_Buck_Bunny_180 10s.webm"); var wrong = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        // the first 6,000 bytes one by one in steps of 7, where the headers lie close, and then all over the film
        Parallel.ForEach(Enumerable.Range(0, 860).Select(i => i * 7).Concat(Enumerable.Range(1, 200).Select(i => (int)(whole.Length * (i / 200.0)) - i % 13)), new ParallelOptions { MaxDegreeOfParallelism = 4 }, cut => Judge(whole[..cut], $"cut at {cut}", wrong));
        Assert.That(wrong.Select(w => $"{w.Value}: {w.Key}"), Is.Empty);
    }

    static void Judge(byte[] file, string what, System.Collections.Concurrent.ConcurrentDictionary<string, string> wrong)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        try { Walk(file, what); }
        catch (AssertionException e) { wrong.TryAdd("goes round", what + " " + e.Message.Trim()); }
        catch (Exception e) { wrong.TryAdd($"{e.GetType().Name} {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(" at SpawnDev.EBML."))?.Trim()}", what); }
        long taken = GC.GetAllocatedBytesForCurrentThread() - before; if (taken > 60_000_000 + file.Length * 400L) wrong.TryAdd("memory", $"{what}: {taken >> 20} MB for {file.Length} bytes");
    }
}
