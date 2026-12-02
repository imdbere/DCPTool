using DcpTool.Core.Export;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DcpTool.Export;

/// <summary>Opening a template, the user's own or the built-in one, the same way for every document.</summary>
internal static class WordTemplate
{
    /// <summary>A writable copy of <paramref name="template"/>, or of the built-in template <paramref name="resource"/> when it is null.</summary>
    public static MemoryStream Load(Stream? template, string resource)
    {
        var buffer = new MemoryStream();
        if (template is not null)
        {
            template.CopyTo(buffer);
        }
        else
        {
            using var builtIn = typeof(WordTemplate).Assembly.GetManifestResourceStream(resource)
                                ?? throw new ExportException("The Word template is missing from the application.");
            builtIn.CopyTo(buffer);
        }

        buffer.Position = 0;
        return buffer;
    }

    public static WordprocessingDocument Open(MemoryStream buffer)
    {
        try
        {
            return WordprocessingDocument.Open(buffer, true);
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or IOException or FileFormatException)
        {
            throw new ExportException("The template is not a Word document (.docx).", ex);
        }
    }

    public static Body BodyOf(WordprocessingDocument doc) =>
        doc.MainDocumentPart?.Document?.Body ?? throw new ExportException("The Word template has no document body.");
}
