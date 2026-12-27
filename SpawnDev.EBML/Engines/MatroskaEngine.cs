using SpawnDev.EBML.Elements;
using SpawnDev.EBML.Extensions;
using SpawnDev.EBML.Crc32;
using SpawnDev.PatchStreams;

namespace SpawnDev.EBML.Engines
{
    /// <summary>
    /// Matroska EBML document engine<br/>
    /// Keeps right what points to a place in the file when an edit moves things: the SeekHead elements, the Cues (cluster, and block in the cluster), and Position and PrevSize of the clusters.<br/>
    /// What pointed to something that was removed is removed, too. A value that did not point to anything before the edit is left as it is, except for a SeekHead entry with only one possible target.
    /// </summary>
    public class MatroskaEngine : DocumentEngine
    {
        const ulong SeekHead = 0x114D9B74, Seek = 0x4DBB, SeekID = 0x53AB, SeekPosition = 0x53AC, Cluster = 0x1F43B675, Position = 0xA7, PrevSize = 0xAB, SimpleBlock = 0xA3, BlockGroup = 0xA0,
            Cues = 0x1C53BB6B, CuePoint = 0xBB, CueTrackPositions = 0xB7, CueClusterPosition = 0xF1, CueRelativePosition = 0xF0, Crc32 = 0xBF, Segment = 0x18538067, Header = 0x1A45DFA3;
        /// <summary>What ends a cluster that does not say how long it is: the elements a Segment holds, and what stands beside a Segment</summary>
        static readonly HashSet<ulong> SegmentLevel = new HashSet<ulong> { SeekHead, 0x1549A966, 0x1654AE6B, 0x1043A770, Cluster, Cues, 0x1941A469, 0x1254C367, Segment, Header };
        static readonly HashSet<ulong> IndexMasters = new HashSet<ulong> { SeekHead, Seek, Cues, CuePoint, CueTrackPositions };
        /// <summary>How much of an element is looked at to know it again: a cluster has its time there, so no two are alike</summary>
        const int StartLength = 64;

        /// <summary>
        /// This constructor can take an existing EBMLDocument and parse it<br/>
        /// This is used by the generic Parser
        /// </summary>
        public MatroskaEngine(EBMLDocument document) : base(document)
        {
            if (document.Stream != null) checkedPatches.Add(document.Stream.PatchId);
        }
        /// <summary>
        /// The elements that get an entry in the SeekHead when they, or the SeekHead, are added to a document
        /// </summary>
        public List<string> DefaultSeekHeadTargets = new List<string> { "Info", "Tracks", "Chapters", "Cues", "Attachments", "Tags" };
        /// <summary>
        /// If true (the default) and the document has a SeekHead, a new element named in DefaultSeekHeadTargets gets an entry in it, and a new SeekHead gets entries for those that are there.<br/>
        /// A SeekHead is never created.
        /// </summary>
        public bool AutoPopulateSeekDefaultTargets { get; set; } = true;
        static readonly string[] DocTypes = new[] { "matroska", "webm" };
        /// <summary>States of the document this engine has seen, and left right: an edit is compared with the last of them</summary>
        readonly HashSet<string> checkedPatches = new HashSet<string>();

        /// <inheritdoc/>
        public override void DocumentCheck(List<BaseElement> changedElements)
        {
            var live = Document.LiveStream;
            if (checkedPatches.Contains(live.PatchId)) return;
            if (DocTypes.Contains(Document.DocType))
            {
                var patches = live.Patches.TakeWhile(o => o.Id != live.PatchId).ToList();
                var before = patches.LastOrDefault(o => checkedPatches.Contains(o.Id)) ?? patches.FirstOrDefault();
                var was = before == null ? null : live.SnapShot(before.Id);
                var start = Document.Offset;
                var segmentsWere = was == null ? new List<Place>() : Walk(was, start, was.Length, null).Where(o => o.Id == Segment).ToList();
                var count = Walk(live, start, live.Length, null).Count(o => o.Id == Segment);
                for (var i = 0; i < count; i++)
                {
                    // read again for each: an edit in one moves the next
                    var segment = Walk(live, start, live.Length, null).Where(o => o.Id == Segment).ElementAt(i);
                    CheckSegment(i, live, segment, was, i < segmentsWere.Count ? segmentsWere[i] : null);
                }
            }
            checkedPatches.Add(live.PatchId);
        }

        void CheckSegment(int index, PatchStream live, Place segment, PatchStream? wasStream, Place? segmentWas)
        {
            var places = Walk(live, segment.DataAt, segment.DataAt + segment.Size, SegmentLevel);
            var were = segmentWas == null ? new List<Place>() : Walk(wasStream!, segmentWas.DataAt, segmentWas.DataAt + segmentWas.Size, SegmentLevel);
            Match(were, places);
            long From(Place place) => place.At - segment.DataAt;
            long Was(Place place) => place.At - segmentWas!.DataAt;
            var wasAt = were.ToDictionary(o => Was(o));
            var isAt = places.ToDictionary(o => From(o));

            // the entries that were there before mean the file as it was. One that is new may mean the file as it is now.
            var oldEntries = new HashSet<string>();
            foreach (var place in were.Where(o => o.Id == SeekHead || o.Id == Cues))
                foreach (var node in Nodes(Read(wasStream!, place)).Where(o => o.Id == Seek || o.Id == CueTrackPositions)) oldEntries.Add(Convert.ToHexString(node.ToBytes()));
            (Place? Target, bool Removed, bool FromOld) Find(Node entry, ulong id, long at)
            {
                Place? old = wasAt.TryGetValue(at, out var o) && o.Id == id ? o : null, now = isAt.TryGetValue(at, out var n) && n.Id == id ? n : null;
                var isOld = oldEntries.Contains(Convert.ToHexString(entry.ToBytes()));
                if (now != null && (!isOld || old == null)) return (now, false, false);
                if (old == null) return (null, false, false);
                return old.Other != null ? (old.Other, false, true) : (null, isOld, true);
            }

            var links = new List<Link>();
            foreach (var place in places)
            {
                if (place.Id == SeekHead || place.Id == Cues) place.Tree = Read(live, place);
                if (place.Tree == null) continue;
                foreach (var node in Nodes(place.Tree).ToList())
                {
                    if (node.Id == Seek)
                    {
                        var idNode = node.Kids!.FirstOrDefault(o => o.Id == SeekID); var value = node.Kids!.FirstOrDefault(o => o.Id == SeekPosition);
                        if (idNode == null || value == null || idNode.Data!.Length is 0 or > 8 || value.Data!.Length > 8) continue;      // not finished yet, or damaged
                        var id = value.ToUInt(idNode.Data); var found = Find(node, id, (long)value.ToUInt());
                        if (found.Removed) { node.Drop(); place.Changed = true; Log("Seek target was removed. Seek element removed."); continue; }
                        if (found.Target == null && places.Count(o => o.Id == id) == 1) found.Target = places.First(o => o.Id == id);
                        if (found.Target != null) links.Add(new Link(place, node, value, () => found.Target.NewAt, found.Target));
                    }
                    else if (node.Id == CueTrackPositions)
                    {
                        var value = node.Kids!.FirstOrDefault(o => o.Id == CueClusterPosition); if (value == null || value.Data!.Length > 8) continue;
                        var found = Find(node, Cluster, (long)value.ToUInt());
                        if (found.Removed) { node.Drop(); if (!node.Parent!.Kids!.Any(o => o.Id == CueTrackPositions)) node.Parent.Drop(); place.Changed = true; Log("Cue target was removed. Cue removed."); continue; }
                        if (found.Target == null) continue;
                        var target = found.Target; links.Add(new Link(place, node, value, () => target.NewAt, target));
                        var inside = node.Kids!.FirstOrDefault(o => o.Id == CueRelativePosition); if (inside == null || inside.Data!.Length > 8) continue;
                        var at = (long)inside.ToUInt();
                        if (found.FromOld && !target.SameAs(target.Other!))
                        {
                            // the cluster itself was edited: the block may be elsewhere in it
                            if (target.Inside == null)
                            {
                                var blocks = Walk(live, target.DataAt, target.DataAt + target.Size, null); var blocksWere = Walk(wasStream!, target.Other!.DataAt, target.Other.DataAt + target.Other.Size, null); Match(blocksWere, blocks);
                                target.Inside = blocksWere.ToDictionary(o => o.At - target.Other.DataAt, o => o.Other == null ? -1 : o.Other.At - target.DataAt);
                            }
                            if (target.Inside.TryGetValue(at, out var now)) at = now;
                            if (at < 0) { inside.Drop(); place.Changed = true; continue; }
                        }
                        links.Add(new Link(place, node, inside, () => at + (at >= target.PrefixLength ? target.PrefixGrowth : 0), target));
                    }
                }
            }

            // Position and PrevSize of the clusters, where they were right
            for (var i = 0; i < places.Count; i++)
            {
                var place = places[i]; if (place.Id != Cluster || place.Other == null) continue;
                var prefix = Prefix(place); if (!prefix.Kids!.Any(o => o.Id is Position or PrevSize)) continue;
                place.Tree = prefix; place.PrefixLength = prefix.Kids!.Sum(o => (long)o.Length);
                var w = place.Other.Index; var previousWas = w > 0 && were[w - 1].Id == Cluster ? were[w - 1].Total : 0;
                foreach (var node in prefix.Kids!)
                {
                    if (node.Data!.Length > 8) continue;
                    if (node.Id == Position && (long)node.ToUInt() == Was(place.Other)) links.Add(new Link(place, node, node, () => place.NewAt, null));
                    if (node.Id == PrevSize && (long)node.ToUInt() == previousWas) { var previous = i > 0 && places[i - 1].Id == Cluster ? places[i - 1] : null; links.Add(new Link(place, node, node, () => previous?.NewTotal ?? 0, null)); }
                }
            }

            // entries for what is new
            var head = places.FirstOrDefault(o => o.Id == SeekHead && o.Tree != null);
            if (AutoPopulateSeekDefaultTargets && head != null)
            {
                var named = places.Where(o => o.Tree != null && o.Id == SeekHead).SelectMany(o => o.Tree!.Kids!).Where(o => o.Id == Seek).Select(o => o.Kids!.FirstOrDefault(k => k.Id == SeekID)).Where(o => o?.Data!.Length is > 0 and <= 8).Select(o => o!.ToUInt()).ToHashSet();
                var wanted = DefaultSeekHeadTargets.Select(o => Document.Parser.GetElement(o, Document.DocType!)?.Id).Where(o => o != null).Select(o => o!.Value).ToHashSet();
                foreach (var place in places.Where(o => (o.Other == null || head.Other == null) && wanted.Contains(o.Id)))
                {
                    if (!named.Add(place.Id)) continue;
                    var seek = new Node(Seek, 1) { Kids = new List<Node>(), Parent = head.Tree }; var value = new Node(SeekPosition, 1) { Data = Array.Empty<byte>(), Parent = seek };
                    seek.Kids.Add(new Node(SeekID, 1) { Data = EBMLConverter.ToUIntBytes(place.Id), Parent = seek }); seek.Kids.Add(value); head.Tree!.Kids!.Add(seek);
                    head.Changed = true; links.Add(new Link(head, seek, value, () => place.NewAt, place)); Log($"Seek added for 0x{place.Id:X}");
                }
            }

            // An index that has lost its last entry goes, and so does what pointed to it
            for (var again = true; again;)
            {
                again = false;
                foreach (var place in places.Where(o => !o.Gone && o.Changed && (o.Id == SeekHead || o.Id == Cues) && !o.Tree!.Kids!.Any(k => k.Id is Seek or CuePoint)))
                {
                    place.Gone = again = true;
                    foreach (var link in links.Where(o => o.Target == place).ToList()) { link.Entry.Drop(); link.Place.Changed = true; }
                    links.RemoveAll(o => o.Target == place || o.Place == place);
                }
            }

            // The positions depend on how long the index is, and that depends on the positions. A number never gets shorter here, so this comes to an end.
            foreach (var place in places) place.Measure();
            for (var moved = true; moved;)
            {
                long at = 0; foreach (var place in places) { place.NewAt = at; at += place.NewTotal; }
                moved = false;
                foreach (var link in links)
                {
                    var value = (ulong)link.Value(); if (link.Node.ToUInt() == value && link.Node.Data!.Length > 0) continue;
                    link.Node.Data = EBMLConverter.ToUIntBytes(value, link.Node.Data!.Length); link.Place.Changed = moved = true;
                }
                if (moved) foreach (var place in places.Where(o => o.Changed)) place.Measure();
            }
            var first = places.FindIndex(o => o.Changed); if (first < 0) return;
            var last = places.FindLastIndex(o => o.Changed);

            // all of it as one change of the stream
            var parts = new List<Stream>(); long? keptFrom = null;
            void Kept(long to)
            {
                // little is copied, much stays where it is. A stream of very many small parts would be slow to read.
                if (keptFrom != null && to > keptFrom) { if (to - keptFrom <= 65536) Copy(ReadBytes(live, keptFrom.Value, to - keptFrom.Value)); else parts.Add(live.Slice(keptFrom.Value, to - keptFrom.Value)); }
                keptFrom = null;
            }
            void Copy(byte[] bytes) { if (parts.Count == 0 || parts[^1] is not MemoryStream copied) parts.Add(copied = new MemoryStream()); copied.Write(bytes); }
            for (var i = first; i <= last; i++)
            {
                var place = places[i];
                if (!place.Changed) { keptFrom ??= place.At; continue; }
                Kept(place.At); if (place.Gone) continue;
                if (place.Id != Cluster) { Copy(place.Tree!.ToBytes(true)); continue; }
                var rest = place.DataAt + place.PrefixLength; var restLength = place.DataAt + place.Size - rest;
                if (place.Tree!.Kids![0].Id == Crc32)
                {
                    var bytes = new byte[restLength]; live.Position = rest; live.ReadExactly(bytes); var sum = 0u;
                    foreach (var node in place.Tree.Kids.Skip(1)) sum = Crc32Algorithm.Append(sum, node.ToBytes());
                    place.Tree.Kids[0].Data = Node.CrcBytes(Crc32Algorithm.Append(sum, bytes));
                }
                Copy(place.Unknown ? ReadBytes(live, place.At, place.HeaderSize) : Node.Head(place.Id, (ulong)(place.Size + place.PrefixGrowth), place.SizeWidth));
                Copy(place.Tree.Kids.SelectMany(o => o.ToBytes()).ToArray());
                keptFrom = rest;
            }
            Kept(places[last].At + places[last].Total);
            var element = Document.Find<MasterElement>("/Segment").ElementAt(index);
            foreach (var part in parts) part.Position = 0;
            live.Position = places[first].At;
            live.Insert(parts, places[last].At + places[last].Total - places[first].At);
            Document.DataChanged(element, places.Sum(o => o.NewTotal));
            Log($"Positions updated in {places.Count(o => o.Changed)} elements");
        }

        record Link(Place Place, Node Entry, Node Node, Func<long> Value, Place? Target);

        /// <summary>An element in the stream: where it is, and how it begins</summary>
        class Place
        {
            public ulong Id; public long At; public int HeaderSize, SizeWidth, Index; public long Size; public bool Unknown; public byte[] Start = Array.Empty<byte>();
            public long DataAt => At + HeaderSize;
            public long Total => HeaderSize + Size;
            /// <summary>The same element before, or after, the edit</summary>
            public Place? Other;
            public Node? Tree; public bool Changed, Gone; public long NewAt, NewTotal, PrefixLength, PrefixGrowth; public Dictionary<long, long>? Inside;
            public bool SameAs(Place o) => Id == o.Id && Size == o.Size && Start.AsSpan().SequenceEqual(o.Start);
            public void Measure()
            {
                if (Gone) { NewTotal = 0; return; }
                if (!Changed || Tree == null) { NewTotal = Total; return; }
                if (Id != Cluster) { NewTotal = Tree.Length; return; }
                PrefixGrowth = Tree.Kids!.Sum(o => (long)o.Length) - PrefixLength;
                NewTotal = (Unknown ? HeaderSize : Node.Head(Id, (ulong)(Size + PrefixGrowth), SizeWidth).Length) + Size + PrefixGrowth;
            }
        }

        /// <summary>An element of an index, in memory</summary>
        class Node
        {
            public readonly ulong Id; readonly int sizeWidth; public byte[]? Data; public List<Node>? Kids; public Node? Parent;
            public Node(ulong id, int sizeWidth) { Id = id; this.sizeWidth = sizeWidth; }
            public ulong ToUInt() => ToUInt(Data!);
            public ulong ToUInt(byte[] data) { ulong v = 0; foreach (var b in data) v = v << 8 | b; return v; }
            public void Drop() => Parent!.Kids!.Remove(this);
            int DataLength => Data?.Length ?? Kids!.Sum(o => o.Length);
            public int Length { get { var n = DataLength; return Head(Id, (ulong)n, sizeWidth).Length + n; } }
            public byte[] ToBytes(bool updateCrc = false) { var ms = new MemoryStream(); Write(ms, updateCrc); return ms.ToArray(); }
            void Write(MemoryStream to, bool updateCrc)
            {
                to.Write(Head(Id, (ulong)DataLength, sizeWidth)); if (Data != null) { to.Write(Data); return; }
                var hasCrc = updateCrc && Kids!.Count > 0 && Kids[0].Id == Crc32; int at = 0;
                foreach (var kid in Kids!) { kid.Write(to, updateCrc); if (kid == Kids[0]) at = (int)to.Length; }
                if (hasCrc && Kids[0].Data!.Length == 4) { var sum = CrcBytes(Crc32Algorithm.Compute(to.GetBuffer(), at, (int)to.Length - at)); to.Position = at - 4; to.Write(sum); to.Position = to.Length; }
            }
            public static byte[] Head(ulong id, ulong size, int sizeWidth) => EBMLStreamExtensions.CreateEBMLHeader(id, size, sizeWidth).ToArray();
            public static byte[] CrcBytes(uint crc) => new[] { (byte)crc, (byte)(crc >> 8), (byte)(crc >> 16), (byte)(crc >> 24) };
        }
        static IEnumerable<Node> Nodes(Node? node) => node == null ? Enumerable.Empty<Node>() : (node.Kids ?? new List<Node>()).SelectMany(o => Nodes(o)).Prepend(node);

        static byte[] ReadBytes(PatchStream stream, long at, long length) { var ret = new byte[length]; stream.Position = at; stream.ReadExactly(ret); return ret; }

        /// <summary>
        /// The elements between two places of a stream. An element that says it is longer than its parent ends with it; where no element can be read, the walk ends.
        /// </summary>
        /// <param name="unknownEnds">What ends an element of unknown size (null: only the end of the parent)</param>
        static List<Place> Walk(PatchStream stream, long from, long to, HashSet<ulong>? unknownEnds)
        {
            var ret = new List<Place>(); to = Math.Min(to, stream.Length); var chunk = new byte[12 + StartLength];
            for (var at = from; at < to;)
            {
                var n = (int)Math.Min(chunk.Length, to - at); if (n < 2) break;
                stream.Position = at; stream.ReadExactly(chunk, 0, n);
                var header = EBMLConverter.ReadElementHeader(n == chunk.Length ? chunk : chunk[..n], out var id, out var size, out var sizeWidth); if (header <= 0 || header > n) break;
                var place = new Place { Id = id, At = at, HeaderSize = header, SizeWidth = sizeWidth, Unknown = size == null, Index = ret.Count };
                var room = to - place.DataAt; place.Size = size == null ? room : (long)Math.Min(size.Value, (ulong)room);
                if (size == null && unknownEnds != null)
                {
                    var end = place.DataAt;
                    foreach (var kid in Walk(stream, place.DataAt, to, null)) { if (unknownEnds.Contains(kid.Id)) break; end = kid.At + kid.Total; }
                    place.Size = end - place.DataAt;
                }
                place.Start = chunk[header..(int)Math.Min(n, Math.Min(header + StartLength, header + place.Size))];
                ret.Add(place); at += place.Total;
            }
            return ret;
        }

        /// <summary>An index as a tree, or null if it is damaged: it is left alone then</summary>
        static Node? Read(PatchStream stream, Place place)
        {
            if (place.Unknown || place.Size > int.MaxValue / 2) return null;
            var data = ReadBytes(stream, place.DataAt, place.Size); var ret = new Node(place.Id, place.SizeWidth); return Fill(ret, data, 0, data.Length) ? ret : null;
        }
        static bool Fill(Node parent, byte[] b, int from, int to)
        {
            parent.Kids = new List<Node>();
            while (from < to)
            {
                var header = EBMLConverter.ReadElementHeader(b[from..Math.Min(to, from + 12)], out var id, out var size, out var sizeWidth);
                if (header <= 0 || size == null || size.Value > (ulong)(to - from - header)) return false;
                var node = new Node(id, sizeWidth) { Parent = parent }; from += header; var end = from + (int)size.Value;
                if (!IndexMasters.Contains(id)) node.Data = b[from..end]; else if (!Fill(node, b, from, end)) return false;
                parent.Kids.Add(node); from = end;
            }
            return true;
        }
        /// <summary>What a cluster has before its first block, as far as it is in the bytes that were read</summary>
        static Node Prefix(Place cluster)
        {
            var ret = new Node(cluster.Id, cluster.SizeWidth) { Kids = new List<Node>() }; var b = cluster.Start;
            for (var at = 0; at < b.Length;)
            {
                var header = EBMLConverter.ReadElementHeader(b[at..Math.Min(b.Length, at + 12)], out var id, out var size, out var sizeWidth);
                if (header <= 0 || size == null || id is SimpleBlock or BlockGroup || size.Value > (ulong)(b.Length - at - header)) break;
                at += header; ret.Kids.Add(new Node(id, sizeWidth) { Data = b[at..(at + (int)size.Value)], Parent = ret }); at += (int)size.Value;
            }
            return ret;
        }

        /// <summary>
        /// Finds each element again after an edit: the unchanged ones by how they begin, an edited one by its neighbours
        /// </summary>
        static void Match(List<Place> were, List<Place> are)
        {
            void Pair(Place a, Place b) { a.Other = b; b.Other = a; }
            int from = 0, back = 0, most = Math.Min(were.Count, are.Count);
            while (from < most && were[from].SameAs(are[from])) { Pair(were[from], are[from]); from++; }
            while (back < most - from && were[^(back + 1)].SameAs(are[^(back + 1)])) { Pair(were[^(back + 1)], are[^(back + 1)]); back++; }
            var left = were.Skip(from).Take(were.Count - back - from).GroupBy(o => (o.Id, o.Size, Convert.ToHexString(o.Start))).ToDictionary(o => o.Key, o => new Queue<Place>(o));
            for (var i = from; i < are.Count - back; i++) if (left.TryGetValue((are[i].Id, are[i].Size, Convert.ToHexString(are[i].Start)), out var same) && same.Count > 0) Pair(same.Dequeue(), are[i]);
            Place? Beside(Place? neighbour, int step) { var i = neighbour?.Other == null ? -1 : neighbour.Other.Index + step; return i >= 0 && i < were.Count ? were[i] : null; }
            for (var i = from; i < are.Count - back; i++)
            {
                if (are[i].Other != null) continue;
                foreach (var candidate in new[] { i == 0 ? were.FirstOrDefault() : Beside(are[i - 1], 1), i == are.Count - 1 ? were.LastOrDefault() : Beside(are[i + 1], -1) })
                    if (candidate != null && candidate.Other == null && candidate.Id == are[i].Id) { Pair(candidate, are[i]); break; }
            }
            foreach (var group in were.Where(o => o.Other == null).GroupBy(o => o.Id).ToList())
            {
                var rest = are.Where(o => o.Other == null && o.Id == group.Key).ToList(); var old = group.ToList(); if (rest.Count == old.Count) for (var i = 0; i < old.Count; i++) Pair(old[i], rest[i]);
            }
        }
    }
}
