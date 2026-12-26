using System.Text;
using System.Xml;

namespace Chummer.Application.Workspaces;

public static class NativeWorkspaceXml
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Keep the original text, including whitespace, the declaration and any extensions.
    // A replacement character could turn an apparently successful download into a different runner.
    public static byte[] EncodeForDownload(string xml)
    {
        if (!xml.StartsWith("<?xml", StringComparison.Ordinal)
            || xml.Length <= 5 || !char.IsWhiteSpace(xml[5]))
            return Utf8.GetBytes(xml);

        using XmlReader reader = XmlReader.Create(new StringReader(xml));
        reader.Read();
        string? declared = reader.GetAttribute("encoding");
        if (declared is null) return Utf8.GetBytes(xml);
        Encoding encoding = Encoding.GetEncoding(
            declared, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        if (encoding.CodePage == Encoding.UTF8.CodePage) return Utf8.GetBytes(xml);

        ReadOnlySpan<byte> prefix = encoding.Preamble;
        var buffer = new byte[checked(prefix.Length + encoding.GetByteCount(xml))];
        prefix.CopyTo(buffer);
        encoding.GetBytes(xml, buffer.AsSpan(prefix.Length));
        return buffer;
    }
}
