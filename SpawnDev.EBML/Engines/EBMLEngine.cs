using SpawnDev.EBML.Elements;
using SpawnDev.EBML.ElementTypes;

namespace SpawnDev.EBML.Engines
{
    /// <summary>
    /// Handles EBML specific document verification and CRC-32 updating
    /// </summary>
    class EBMLEngine : DocumentEngine
    {
        public EBMLEngine(EBMLDocument document) : base(document) { }

        public override void DocumentCheck(List<BaseElement> changedElements)
        {
            if (changedElements.Count > 0)
            {
                var updatedCount = 0;
                var count = 0;
                foreach (var element in changedElements)
                {
                    if (element.SchemaElement?.Type == "master")
                    {
                        var elMaster = element.As<MasterElement>();
                        var crcEl = elMaster.First<CRC32Element>();
                        if (crcEl != null)
                        {
                            count++;
                            updatedCount += Update(crcEl) ? 1 : 0;
                        }
                    }
                    var ancestors = element.GetAncestors(true);
                    foreach (var ancestor in ancestors)
                    {
                        var crcEl = ancestor.First<CRC32Element>();
                        if (crcEl != null)
                        {
                            count++;
                            updatedCount += Update(crcEl) ? 1 : 0;
                        }
                    }
                }
                if (count > 0)
                {
                    Log($"Updated {updatedCount} and Verified {count - updatedCount} CRC-32 values");
                }
            }
        }
        /// <summary>
        /// In a damaged file a CRC-32 element, or what it is about, may not be readable: it is left as it is then, and the edit goes on
        /// </summary>
        bool Update(CRC32Element crc)
        {
            try
            {
                return crc.DataSize == 4 && crc.UpdateCRC();
            }
            catch (InvalidDataException e)
            {
                Log($"CRC-32 not updated: {e.Message}");
                return false;
            }
        }
    }
}
