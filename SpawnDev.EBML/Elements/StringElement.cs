using SpawnDev.EBML.Extensions;
using System.Text;

namespace SpawnDev.EBML.Elements
{
    public class StringElement : BaseElement
    {
        /// <summary>
        /// The element type name
        /// </summary>
        public const string TypeNameString = "string";
        /// <summary>
        /// The element type name
        /// </summary>
        public const string TypeNameUTF8  = "utf-8";
        protected override string DataToDataString()
        {
            return Data;
        }
        protected override void DataFromDataString(string value)
        {
            Data = value ?? "";
        }
        public string Data
        {
            get
            {
                var bytes = ElementDataToBytes();
                return (IsUTF8 ? System.Text.Encoding.UTF8 : System.Text.Encoding.ASCII).GetString(bytes).TrimEnd('\0');
            }
            set
            {
                ReplaceData((IsUTF8 ? Encoding.UTF8 : Encoding.ASCII).GetBytes(value ?? ""));
            }
        }
        public bool IsUTF8 => SchemaElement?.Type == "utf-8";
        public StringElement(EBMLDocument document, ElementStreamInfo element) : base(document, element) { }
    }
}
