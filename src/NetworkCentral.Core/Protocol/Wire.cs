using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace NetworkCentral.Core.Protocol
{
    /// <summary>
    /// Packs message text for XProtect's message bus. A large site's view is a few hundred kilobytes of JSON;
    /// compressed it is a small fraction of that, which keeps it well under any message size limit.
    /// </summary>
    public static class Wire
    {
        private const string Prefix = "gz1:";

        public static string Pack(string text)
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(raw, 0, raw.Length);
            return Prefix + Convert.ToBase64String(output.ToArray());
        }

        public static string Unpack(object? data)
        {
            if (!(data is string text)) throw new FormatException("The message carried no text.");
            if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return text;
            byte[] packed = Convert.FromBase64String(text.Substring(Prefix.Length));
            using var input = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress);
            using var reader = new StreamReader(input, Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
