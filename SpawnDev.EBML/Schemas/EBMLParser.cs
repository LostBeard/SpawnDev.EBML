using System.Diagnostics.CodeAnalysis;
using SpawnDev.EBML.Elements;
using SpawnDev.EBML.ElementTypes;
using SpawnDev.EBML.Engines;
using SpawnDev.EBML.Extensions;
using SpawnDev.EBML.Matroska;
using System.Reflection;

namespace SpawnDev.EBML.Schemas
{
    /// <summary>
    /// This class can parse EBML schema XML and use the parsed schemas to parse, edit, and create EBML documents
    /// </summary>
    public class EBMLParser
    {
        /// <summary>
        /// EBML string "ebml"
        /// </summary>
        public const string EBMLSchemaName = "ebml";

        public const string EBMLElementName = "EBML";

        public const string EBMLElementId = "0x1A45DFA3";
        /// <summary>
        /// Allowed path delimiters
        /// </summary>
        public static char[] PathDelimiters { get; } = new char[] { '\\', '/' };
        /// <summary>
        /// Default Path delimiter<br/>
        /// </summary>
        public static char PathDelimiter { get; } = '/';
        /// <summary>
        /// Index delimiter that can be used in path queries
        /// </summary>
        public static char IndexDelimiter { get; } = ',';
        /// <summary>
        /// Loaded schemas
        /// </summary>
        public Dictionary<string, Schema> Schemas { get; } = new Dictionary<string, Schema>();
        /// <summary>
        /// Document engines can handle document events and provide additional functionality<br/>
        /// For example:<br/>
        /// The included EBML document engine can keep CRC-32 elements up to date if a document is modified.<br/>
        /// The included Matroska document engine can auto-populate SeekHead elements and keep the data in a SeekHead element up to date if a document is modified.<br/>
        /// </summary>
        public IEnumerable<EngineInfo> DocumentEngines => _EBMLDocumentEngines;
        /// <summary>
        /// Create a new ShemaSet and load defaults parser configuration
        /// </summary>
        /// <param name="defaultConfig">If true, all included schemas and document engines will be loaded</param>
        public EBMLParser(bool defaultConfig = true)
        {
            if (defaultConfig)
            {
                LoadDefaultSchemas();
                //RegisterDocumentEngine<EBMLEngine>();
                //RegisterDocumentEngine<MatroskaEngine>();
                // Add default types to use based on DocType
                // Elements can also be cast to other Element types using Element.As<TElement>()
                DocumentElementTypes.Add("ebml", new Dictionary<string, Type>
                {
                    { "EBML", typeof(EBMLHeader) },
                    { "CRC-32", typeof(CRC32Element) },
                    { "Void", typeof(VoidElement) },
                });
                var matroska = new Dictionary<string, Type>
                {
                    { nameof(Block), typeof(Block) },
                    { nameof(SimpleBlock), typeof(SimpleBlock) },
                    { nameof(Segment), typeof(Segment) },
                    { nameof(Cluster), typeof(Cluster) },
                };
                DocumentElementTypes.Add("matroska", matroska);
                DocumentElementTypes.Add("webm", new Dictionary<string, Type>(matroska));
            }
        }
        /// <summary>A walk through a document goes no deeper than this. Matroska needs less than ten; elements that may lie in themselves would let a damaged file nest without end.</summary>
        internal const int MaxDepth = 64;
        /// <summary>
        /// Reads the DocType at the stream's position. It decides which schema the rest is read by, so a damaged one is refused: with bytes of its neighbours in the name nothing behind it would be found, and nobody would know why.
        /// </summary>
        /// <param name="size">What its header names</param>
        /// <param name="end">Where the element it lies in ends</param>
        internal static string ReadDocType(Stream stream, long size, long end)
        {
            if (size < 0 || size > 256 || size > end - stream.Position) throw new InvalidDataException($"The DocType names {size} bytes, and the EBML header has {Math.Max(0, end - stream.Position)} more.");
            return stream.ReadEBMLStringASCII((int)size);
        }
        public static ulong EBMLId { get; } = 0x1A45DFA3;
        public bool IsEBML(Stream stream)
        {
            if (stream == null || stream.Length - stream.Position < 4) return false;
            var pos = stream.Position;
            var id = stream.ReadEBMLElementIdRaw();
            stream.Position = pos;
            return id == EBMLId;
        }
        /// <summary>
        /// Loads schema XMLs that are included with SpawnDev.EBML (currently ebml, matroska, and webm)
        /// </summary>
        /// <param name="predicate">Optional predicate for selective schema loading</param>
        /// <returns></returns>
        public List<Schema> LoadDefaultSchemas(Func<string, bool>? predicate = null)
        {
            var assembly = Assembly.GetExecutingAssembly();
            return LoadEmbeddedSchemaXMLs(assembly, predicate);
        }
        /// <summary>
        /// Parses an xml document into a list of EBML schema
        /// </summary>
        /// <param name="xml"></param>
        /// <returns></returns>
        public List<Schema> ParseSchemas(string xml)
        {
            var schemas = Schema.FromXML(xml);
            foreach (var schema in schemas)
            {
                Schemas[schema.DocType] = schema;
            }
            return schemas;
        }
        /// <summary>
        /// Parses a stream returning EBML documents as they are found<br/>
        /// </summary>
        /// <param name="stream">The stream to read EBMLDocuments from</param>
        /// <returns></returns>
        public IEnumerable<EBMLDocument> ParseDocuments(Stream stream)
        {
            var startPos = stream.Position;
            while (startPos < stream.Length)
            {
                stream.Position = startPos;
                var isEBML = IsEBML(stream);
                stream.Position = startPos;
                if (!isEBML) yield break;
                var doc = new EBMLDocument(stream, this);
                var docSize = doc.TotalSize;
                if (docSize == 0)
                {
                    yield break;
                }
                startPos = startPos + docSize;
                yield return doc;
            }
        }
        /// <summary>
        /// parses a single EBML document from the stream
        /// </summary>
        /// <param name="stream"></param>
        /// <param name="filename"></param>
        /// <returns></returns>
        public EBMLDocument? ParseDocument(Stream stream, string? filename = null)
        {
            var startPos = stream.Position;
            var isEBML = IsEBML(stream);
            stream.Position = startPos;
            if (!isEBML) return null;
            return new EBMLDocument(stream, this, filename);
        }
        /// <summary>
        /// Creates a new EBML document with the specified DocType
        /// </summary>
        /// <param name="docType"></param>
        /// <param name="filename"></param>
        /// <returns></returns>
        public EBMLDocument CreateDocument(string docType, string? filename = null) => new EBMLDocument(docType, this);
        /// <summary>
        /// Returns the element name the Element type is associated with
        /// </summary>
        /// <typeparam name="TElement"></typeparam>
        /// <param name="docType"></param>
        /// <returns></returns>
        public static string? GetElementNameFromType<TElement>() where TElement : BaseElement
        {
            var typeT = typeof(TElement);
            var elementNameAttribute = typeT.GetCustomAttribute<ElementNameAttribute>();
            return elementNameAttribute?.Name ?? typeT.Name;
        }
        //public static ulong GetElementIdFromType<TElement>() where TElement : BaseElement
        //{
        //    var typeT = typeof(TElement);
        //    var elementNameAttribute = typeT.GetCustomAttribute<ElementIdAttribute>();
        //    return elementNameAttribute?.Id ?? 0;
        //}
        /// <summary>
        /// Returns a docType specific Element Type if found, otherwise returns the default type for that element.<br/>
        /// elementType:<br/>
        /// - master<br/>
        /// - uinteger<br/>
        /// - integer<br/>
        /// - float<br/>
        /// - binary<br/>
        /// - string<br/>
        /// - utf-8<br/>
        /// - date<br/>
        /// </summary>
        /// <param name="elementType"></param>
        /// <param name="elementName"></param>
        /// <param name="docType"></param>
        /// <returns></returns>
        [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        // the types this library registers itself; an application's own come through SetElementType, which keeps their constructors
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(EBMLHeader))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(CRC32Element))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(VoidElement))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(Block))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(SimpleBlock))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(Segment))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(Cluster))]
        [UnconditionalSuppressMessage("Trimming", "IL2068", Justification = "What DocumentElementTypes holds keeps its constructors: see above")]
        [UnconditionalSuppressMessage("Trimming", "IL2073", Justification = "What DocumentElementTypes holds keeps its constructors: see above")]
        public Type GetElementType(string? elementType, string? elementName, string? docType)
        {
            if (!string.IsNullOrEmpty(elementName))
            {
                if (!string.IsNullOrEmpty(docType) && DocumentElementTypes.TryGetValue(docType, out var elementTypes) && elementTypes.TryGetValue(elementName, out var type))
                {
                    return type!;
                }
                if (docType != EBMLSchemaName && DocumentElementTypes.TryGetValue(EBMLSchemaName, out var ebmlTypes) && ebmlTypes.TryGetValue(elementName, out var ebmlType))
                {
                    return ebmlType!;
                }
            }
            switch (elementType)
            {
                case "master": return typeof(MasterElement);
                case "uinteger": return typeof(UintElement);
                case "integer": return typeof(IntElement);
                case "float": return typeof(FloatElement);
                case "string": return typeof(StringElement);
                case "utf-8": return typeof(StringElement);
                case "binary": return typeof(BinaryElement);
                case "date": return typeof(DateElement);
                default: return typeof(UnknownElement);
            }
        }
        /// <summary>
        /// The Element types to use by DocType and element name. An application that is published trimmed adds its own with <see cref="SetElementType"/>, or their constructors may be missing.
        /// </summary>
        public Dictionary<string, Dictionary<string, Type>> DocumentElementTypes = new Dictionary<string, Dictionary<string, Type>>();
        /// <summary>
        /// Uses <typeparamref name="TElement"/> for the elements named <paramref name="elementName"/> in documents of <paramref name="docType"/>
        /// </summary>
        public void SetElementType<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TElement>(string docType, string elementName) where TElement : BaseElement
        {
            if (!DocumentElementTypes.TryGetValue(docType, out var types)) DocumentElementTypes[docType] = types = new Dictionary<string, Type>();
            types[elementName] = typeof(TElement);
        }
        /// <summary>
        /// Returns a list of valid schema elements for a specified DocType
        /// </summary>
        /// <param name="docType"></param>
        /// <returns></returns>
        public Dictionary<ulong, SchemaElement> GetElements(string? docType = EBMLSchemaName)
        {
            var ret = docType != EBMLSchemaName && Schemas.TryGetValue(EBMLSchemaName, out var ebmlSchema) ? new Dictionary<ulong, SchemaElement>(ebmlSchema.Elements) : new Dictionary<ulong, SchemaElement>();
            if (!string.IsNullOrEmpty(docType) && Schemas.TryGetValue(docType, out var schema))
            {
                foreach (var kvp in schema.Elements)
                {
                    ret[kvp.Key] = kvp.Value;
                }
            }
            return ret;
        }
        /// <summary>
        /// Returns the schema for the given element id
        /// </summary>
        /// <param name="id"></param>
        /// <param name="docType"></param>
        /// <returns></returns>
        public SchemaElement? GetElement(ulong id, string? docType = EBMLSchemaName)
        {
            if (!string.IsNullOrEmpty(docType) && Schemas.TryGetValue(docType, out var schema) && schema.Elements.TryGetValue(id, out var element)) return element;
            return docType != EBMLSchemaName ? GetElement(id) : null;
        }
        /// <summary>
        /// Returns the schema for the given element name
        /// </summary>
        /// <param name="name"></param>
        /// <param name="docType"></param>
        /// <returns></returns>
        public SchemaElement? GetElement(string name, string? docType = EBMLSchemaName)
        {
            if (!string.IsNullOrEmpty(docType) && Schemas.TryGetValue(docType, out var schema))
            {
                var tmp = schema.Elements.Values.FirstOrDefault(o => o.Name == name);
                if (tmp != null) return tmp;
            }
            return docType != EBMLSchemaName ? GetElement(name) : null;
        }
        /// <summary>
        /// Returns true if the MasterElement can contain the schema element
        /// </summary>
        /// <param name="parent"></param>
        /// <param name="schemaElement"></param>
        /// <returns></returns>
        public bool CheckParent(MasterElement? parent, SchemaElement? schemaElement)
        {
            if (parent == null)
            {
                // must be a top-level allowed object
                return false;
            }
            if (schemaElement == null)
            {
                return false;
            }
            var elementName = schemaElement.Name;
            if (elementName == "CRC-32" || elementName == "Void")
            {
                var nmt = true;
            }
            var parentPath = parent.Path;
            var path = $@"{parentPath.TrimEnd(PathDelimiters)}{PathDelimiter}{elementName}";
            var depth = parent.Depth + 1;
            if (path == schemaElement.Path)
            {
                return true;
            }
            else if (schemaElement.MinDepth > depth)
            {
                return false;
            }
            else if (path == schemaElement.Path.Replace("+", ""))
            {
                // TODO - better check than this
                // this won't work for nested which is what + indicates is possible
                // Tags
                return true;
            }
            return schemaElement.IsGlobal;
        }
        public bool CheckParent(string parentPath, SchemaElement schemaElement)
        {
            if (parentPath == null || schemaElement == null) return false;
            var path = $@"{parentPath.TrimEnd(PathDelimiters)}{PathDelimiter}{schemaElement.Name}";
            var depth = parentPath.Split(PathDelimiters, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Length + 1;
            if (path == schemaElement.Path)
            {
                return true;
            }
            else if (schemaElement.MinDepth > depth)
            {
                return false;
            }
            else if (path == schemaElement.Path.Replace("+", ""))
            {
                // TODO - better check than this
                // this won't work for nested which is what + indicates is possible
                // Tags
                return true;
            }
            return schemaElement.IsGlobal;
        }
        /// <summary>
        /// Given a container chain (nested elements) the parents are checked starting from the last up to the first<br/>
        /// removing invalid parents until a valid parent is found<br/>
        /// Used to determine when an element of unknown size ends
        /// </summary>
        /// <param name="parents"></param>
        /// <param name="schemaElement"></param>
        /// <returns></returns>
        public List<MasterElement> CheckParents(List<MasterElement> parents, SchemaElement? schemaElement)
        {
            if (schemaElement == null)
            {
                return parents;
            }
            var tmp = parents.ToList();
            bool ret = false;
            while (!ret && tmp.Count > 0)
            {
                ret = CheckParent(tmp.LastOrDefault(), schemaElement);
                if (!ret) tmp.RemoveAt(tmp.Count - 1);
            }
            return tmp;
        }
        /// <summary>
        /// Register a document engine that can handle document events and provide additional tools for a document
        /// </summary>
        public void RegisterDocumentEngine([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type engineType)
        {
            var ebmlDocumentParserInfo = new EngineInfo(engineType);
            _EBMLDocumentEngines.Add(ebmlDocumentParserInfo);
        }
        /// <summary>
        /// Register a document engine that can handle document events and provide additional tools for a document
        /// </summary>
        public void RegisterDocumentEngine<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TEBMLDocumentEngine>() where TEBMLDocumentEngine : DocumentEngine
        {
            var ebmlDocumentParserInfo = new EngineInfo(typeof(TEBMLDocumentEngine));
            _EBMLDocumentEngines.Add(ebmlDocumentParserInfo);
        }
        /// <summary>
        /// Register a document engine that can handle document events and provide additional tools for a document
        /// </summary>
        public void RegisterDocumentEngine<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TEBMLDocumentEngine>(Func<EBMLDocument, DocumentEngine> factory) where TEBMLDocumentEngine : DocumentEngine
        {
            var ebmlDocumentParserInfo = new EngineInfo(typeof(TEBMLDocumentEngine), factory);
            _EBMLDocumentEngines.Add(ebmlDocumentParserInfo);
        }
        /// <summary>
        /// Register a document engine that can handle document events and provide additional tools for a document
        /// </summary>
        public void RegisterDocumentEngine([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type engineType, Func<EBMLDocument, DocumentEngine> factory)
        {
            var ebmlDocumentParserInfo = new EngineInfo(engineType, factory);
            _EBMLDocumentEngines.Add(ebmlDocumentParserInfo);
        }
        private List<Schema> LoadEmbeddedSchemaXMLs(Assembly assembly, Func<string, bool>? predicate = null)
        {
            var ret = new List<Schema>();
            var resourceNames = GetEmbeddedSchemasXMLResourceNames(assembly);
            if (predicate != null) resourceNames = resourceNames.Where(predicate).ToArray();
            foreach (var resourceName in resourceNames)
            {
                var tmp = LoadEmbeddedSchemaXML(assembly, resourceName);
                ret.AddRange(tmp);
            }
            return ret;
        }
        private List<Schema> LoadEmbeddedSchemaXML(Assembly assembly, string resourceName)
        {
            var xml = ReadEmbeddedResourceString(assembly, resourceName);
            return string.IsNullOrEmpty(xml) ? new List<Schema>() : ParseSchemas(xml);
        }
        private string[] GetEmbeddedSchemasXMLResourceNames(Assembly assembly)
        {
            var ret = new List<string>();
            var temp = assembly.GetManifestResourceNames();
            foreach (var name in temp)
            {
                if (!name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                ret.Add(name);
            }
            return ret.ToArray();
        }
        private string? ReadEmbeddedResourceString(Assembly assembly, string resourceName)
        {
            try
            {
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream == null) return null;
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch
            {
                return null;
            }
        }
        private List<EngineInfo> _EBMLDocumentEngines { get; } = new List<EngineInfo>();
    }
}
