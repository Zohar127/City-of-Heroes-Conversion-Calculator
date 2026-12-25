using System.IO.Compression;

namespace CohConverter.Core.Data;

/// <summary>
/// Some servers send gzip or Brotli bodies that the HTTP stack doesn't unpack (for example a pre-compressed .json file
/// without a Content-Encoding header). This unpacks gzip by its magic bytes so JSON parsing always sees plain text.
/// </summary>
public static class HttpBody
{
    public static byte[] Decode(byte[] body)
    {
        if (body.Length >= 2 && body[0] == 0x1F && body[1] == 0x8B)
        {
            using var gz = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
            using var outStream = new MemoryStream();
            gz.CopyTo(outStream);
            return Decode(outStream.ToArray());
        }
        // Skip a UTF-8 byte order mark if present.
        if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF) return body[3..];
        return body;
    }
}
