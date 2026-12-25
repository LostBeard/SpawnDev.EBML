using System.Diagnostics.CodeAnalysis;
namespace SpawnDev.EBML.Engines
{
    /// <summary>
    /// Information about a document engine
    /// </summary>
    public class EngineInfo
    {
        /// <summary>
        /// Engine Type
        /// </summary>
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        public Type EngineType { get; private set; }
        /// <summary>
        /// Engine factory that will be called when the engine is being attached to a new Document
        /// </summary>
        private Func<EBMLDocument, DocumentEngine>? Factory { get; set; }
        /// <summary>
        /// Creates a new engine info
        /// </summary>
        /// <param name="type"></param>
        /// <param name="factory"></param>
        public EngineInfo([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type, Func<EBMLDocument, DocumentEngine>? factory = null)
        {
            EngineType = type;
            Factory = factory;
        }
        /// <summary>
        /// Creates a new instance of the document engine
        /// </summary>
        /// <param name="doc"></param>
        /// <returns></returns>
        public DocumentEngine Create(EBMLDocument doc)
        {
            return Factory != null ? Factory(doc) : (DocumentEngine)Activator.CreateInstance(EngineType, new object?[] { doc })!;
        }
    }
}
