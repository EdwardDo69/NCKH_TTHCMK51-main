using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace AiService.Api.Editorial;

public sealed class DocumentTextReader
{
    public const long FileLimit = 10 * 1024 * 1024;
    public const int ReviewLimit = 60_000;
    public const int SourceLimit = 300_000;
    private const int MaxScanPages = 20;
    private const int MaxPdfPages = 250;
    private const int MaxSourcePdfPages = 1_000;
    private const int SourcePdfTextLimit = 2_000_000;
    private readonly SemaphoreSlim _extractors = new(2);

    public static string FileName(IFormFile file)
    {
        var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (name.Length == 0 || name.Length > 240 || name.Any(char.IsControl) ||
            Path.GetExtension(name).ToLowerInvariant() is not (".doc" or ".docx" or ".pdf"))
            throw new EditorialInputException("Chỉ hỗ trợ tệp .doc, .docx hoặc .pdf với tên tệp hợp lệ.");
        if (file.Length is <= 0 or > FileLimit)
            throw new EditorialInputException("Tệp phải có nội dung và dung lượng tối đa 10 MB.");
        return name;
    }

    public Task<string> ReadAsync(IFormFile file, int textLimit, CancellationToken ct) =>
        ReadDocumentAsync(file, textLimit, false, null, ct);

    internal Task<string> ReadSourcePdfAsync(IFormFile file, Action<int, int> progress, CancellationToken ct) =>
        ReadDocumentAsync(file, SourcePdfTextLimit, true, progress, ct);

    private async Task<string> ReadDocumentAsync(IFormFile file, int textLimit, bool extendedPdf,
        Action<int, int>? progress, CancellationToken ct)
    {
        var name = FileName(file);
        await _extractors.WaitAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(extendedPdf ? TimeSpan.FromMinutes(30) : TimeSpan.FromSeconds(100));
        try
        {
            var extension = Path.GetExtension(name).ToLowerInvariant();
            string text;
            if (extension == ".docx")
            {
                using var stream = file.OpenReadStream();
                text = ReadDocx(stream);
            }
            else
            {
                var folder = Directory.CreateTempSubdirectory("chinhluan-");
                try
                {
                    var path = Path.Combine(folder.FullName, "document" + extension);
                    await using (var destination = File.Create(path))
                        await file.CopyToAsync(destination, timeout.Token);
                    text = extension == ".doc"
                        ? await RunAsync("antiword", ["-w", "0", "-m", "UTF-8.txt", path], timeout.Token)
                        : await ReadPdfAsync(path, folder.FullName, textLimit, extendedPdf, progress, timeout.Token);
                }
                finally
                {
                    folder.Delete(recursive: true);
                }
            }

            return Validate(text, textLimit);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new EditorialInputException("Tệp mất quá nhiều thời gian để đọc. Hãy chia tệp thành các phần nhỏ hơn.");
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException)
        {
            throw new EditorialInputException("Không đọc được nội dung tệp. Hãy kiểm tra định dạng hoặc mật khẩu bảo vệ.");
        }
        finally
        {
            _extractors.Release();
        }
    }

    public static string Validate(string value, int limit)
    {
        var text = value.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\0', ' ').Trim();
        if (text.Length > limit)
            throw new EditorialInputException($"Văn bản vượt quá giới hạn {limit:N0} ký tự. Hãy chia thành các phần nhỏ hơn.");
        if (text.Length == 0)
            throw new EditorialInputException("Chưa có văn bản có thể đọc được.");
        return text;
    }

    private static string ReadDocx(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var entry = (archive.GetEntry("word/document.xml")
            ?? throw new InvalidDataException()).Open();
        using var reader = XmlReader.Create(entry, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 12_000_000
        });
        var xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        XNamespace ns = xml.Root?.Name.Namespace ?? throw new InvalidDataException();
        var body = xml.Root.Element(ns + "body") ?? throw new InvalidDataException();
        return string.Join('\n', body.Descendants(ns + "p").Select(paragraph => string.Concat(
            paragraph.Descendants().Where(node => node.Ancestors(ns + "p").FirstOrDefault() == paragraph)
                .Select(node => node.Name.LocalName switch
                {
                    "t" when node.Name.Namespace == ns => node.Value,
                    "tab" when node.Name.Namespace == ns => "\t",
                    "br" or "cr" when node.Name.Namespace == ns => "\n",
                    _ => ""
                }))));
    }

    private static async Task<string> ReadPdfAsync(string path, string folder, int textLimit, bool extendedPdf,
        Action<int, int>? progress, CancellationToken ct)
    {
        var pageLimit = extendedPdf ? MaxSourcePdfPages : MaxPdfPages;
        var last = (pageLimit + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var raw = await RunAsync("pdftotext", ["-enc", "UTF-8", "-f", "1", "-l", last, path, "-"], ct,
            Math.Max(SourceLimit, textLimit) + 50_000);
        var pages = raw.Split('\f').ToList();
        if (pages.Count > 1 && pages[^1].Length == 0)
            pages.RemoveAt(pages.Count - 1);
        if (pages.Count > pageLimit)
            throw new EditorialInputException($"Tệp PDF vượt quá {pageLimit:N0} trang. Hãy chia tệp thành các phần nhỏ hơn.");
        var scans = Enumerable.Range(0, pages.Count).Where(i => !pages[i].Any(char.IsLetterOrDigit)).ToArray();
        if (!extendedPdf && scans.Length > MaxScanPages)
            throw new EditorialInputException($"Tệp có hơn {MaxScanPages} trang cần OCR. Hãy chia tệp hoặc dùng bản PDF có lớp văn bản.");
        var processed = 0;
        var characters = pages.Sum(page => page.Length);
        if (scans.Length > 0) progress?.Invoke(0, scans.Length);
        foreach (var batch in scans.Chunk(extendedPdf ? 2 : 1))
        {
            var recognized = await Task.WhenAll(batch.Select(i => ReadScanAsync(path, folder, i, ct)));
            for (var i = 0; i < batch.Length; i++)
            {
                characters += recognized[i].Length - pages[batch[i]].Length;
                pages[batch[i]] = recognized[i];
            }
            if (characters > textLimit + 50_000)
                throw new EditorialInputException($"Văn bản vượt quá giới hạn {textLimit:N0} ký tự. Hãy chia tệp thành các phần nhỏ hơn.");
            processed += batch.Length;
            progress?.Invoke(processed, scans.Length);
        }
        return string.Join("\n\n", pages.Select(page => page.Trim()));
    }

    private static async Task<string> ReadScanAsync(string path, string folder, int index, CancellationToken ct)
    {
        var number = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var image = Path.Combine(folder, $"scan-{number}");
        await RunAsync("pdftoppm", ["-f", number, "-l", number, "-scale-to", "2200", "-gray", "-png", "-singlefile", path, image], ct);
        try
        {
            return await RunAsync("tesseract", [image + ".png", "stdout", "-l", "vie+eng"], ct);
        }
        finally
        {
            File.Delete(image + ".png");
        }
    }

    private static async Task<string> RunAsync(string program, string[] args, CancellationToken ct, int outputLimit = SourceLimit + 50_000)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        if (program == "tesseract") start.Environment["OMP_THREAD_LIMIT"] = "1";
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            throw new EditorialInputException("Máy chủ chưa cài công cụ đọc định dạng tệp này.");
        }

        try
        {
            var errors = process.StandardError.ReadToEndAsync(ct);
            var output = new StringBuilder();
            var buffer = new char[8_192];
            int count;
            while ((count = await process.StandardOutput.ReadAsync(buffer.AsMemory(), ct)) > 0)
            {
                output.Append(buffer, 0, count);
                if (output.Length > outputLimit)
                    throw new EditorialInputException("Tệp có quá nhiều văn bản. Hãy chia tệp thành các phần nhỏ hơn.");
            }
            await process.WaitForExitAsync(ct);
            await errors;
            if (process.ExitCode != 0)
                throw new InvalidDataException();
            return output.ToString();
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}
