using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace TalentPipeline.MenteeProfiles;

internal static class ResumeTextReader
{
    private const int MaxCharacters = 120_000;
    private const int MaxPdfPages = 40;
    private const long MaxExpandedDocxBytes = 20_000_000;

    public static (string? Text, string? FailureReason) Read(string format, byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var text = format switch
            {
                "txt" => ReadText(stream),
                "docx" => ReadDocx(stream),
                "pdf" => ReadPdf(stream),
                _ => throw new InvalidDataException()
            };
            if (string.IsNullOrWhiteSpace(text))
                return (null, format == "pdf" ? "NoExtractablePdfText" : "NoSafeProfessionalEvidence");
            return (text, null);
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            // Parser errors can include document content. Persist only a fixed outcome code.
            return (null, "UnreadableResume");
        }
    }

    private static string ReadText(Stream stream)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        var chars = new char[MaxCharacters + 1];
        var count = reader.ReadBlock(chars, 0, chars.Length);
        if (count > MaxCharacters || Array.IndexOf(chars, '\0', 0, count) >= 0)
            throw new InvalidDataException();
        return new string(chars, 0, count);
    }

    private static string ReadDocx(Stream stream)
    {
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            if (archive.Entries.Count > 300 || archive.Entries.Sum(entry => entry.Length) > MaxExpandedDocxBytes)
                throw new InvalidDataException();
        }
        stream.Position = 0;
        using var document = WordprocessingDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = MaxCharacters });
        var body = document.MainDocumentPart?.Document.Body ?? throw new InvalidDataException();
        return CombineLines(body.Descendants<Paragraph>().Select(paragraph => paragraph.InnerText));
    }

    private static string ReadPdf(Stream stream)
    {
        using var document = PdfDocument.Open(stream);
        if (document.NumberOfPages > MaxPdfPages)
            throw new InvalidDataException();
        return CombineLines(document.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
    }

    private static string CombineLines(IEnumerable<string> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            if (text.Length + line.Length >= MaxCharacters)
                throw new InvalidDataException();
            text.AppendLine(line);
        }
        return text.ToString();
    }
}
