using System.Text;
using MyTextEditor.Core.Models;

namespace MyTextEditor.Core;

public readonly record struct FileSyncStamp(bool Exists, long Length, DateTime LastWriteUtc, DateTime CreationUtc)
{
    public static FileSyncStamp Read(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        info.Refresh();
        return info.Exists ? new(true, info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc) : default;
    }
}

public sealed class DocumentFileService
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    static DocumentFileService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public Task<DocumentState> LoadAsync(string filePath, CancellationToken cancellationToken = default) =>
        LoadDocumentAsync(filePath, null, cancellationToken);

    public Task<DocumentState> LoadAsync(string filePath, DocumentEncodingKind encoding, CancellationToken cancellationToken = default) =>
        LoadDocumentAsync(filePath, encoding, cancellationToken);

    private async Task<DocumentState> LoadDocumentAsync(string filePath, DocumentEncodingKind? encoding, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var bytes = await ReadEditorFileAsync(filePath, cancellationToken).ConfigureAwait(false);
        var detected = ResolveEncoding(bytes, encoding);
        var preambleLength = detected.PreambleLength;
        var text = detected.Encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);

        return new DocumentState
        {
            FilePath = Path.GetFullPath(filePath),
            Text = text,
            IsModified = false,
            Encoding = detected.Encoding,
            HasByteOrderMark = detected.HasBom,
            NewLine = TextLines.DetectNewLine(text)
        };
    }

    public Task<DocumentLoadBuffer> LoadBufferAsync(
        string filePath,
        CancellationToken cancellationToken = default) => LoadBufferInternalAsync(filePath, null, cancellationToken);

    public Task<DocumentLoadBuffer> LoadBufferAsync(string filePath, DocumentEncodingKind encoding,
        CancellationToken cancellationToken = default) => LoadBufferInternalAsync(filePath, encoding, cancellationToken);

    private async Task<DocumentLoadBuffer> LoadBufferInternalAsync(string filePath, DocumentEncodingKind? encoding,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var bytes = await ReadEditorFileAsync(filePath, cancellationToken).ConfigureAwait(false);
        var readElapsed = timer.Elapsed;
        timer.Restart();
        (Encoding Encoding, bool HasBom, int PreambleLength) detected;
        ReadOnlyMemory<byte> utf8Buffer;
        var hasDecodingReplacements = false;
        try
        {
            detected = ResolveEncoding(bytes, encoding);
            var sourceBytes = bytes.AsMemory(detected.PreambleLength);
            // ResolveEncoding has already validated the entire UTF-8 buffer.
            utf8Buffer = detected.Encoding.CodePage == Encoding.UTF8.CodePage
                ? sourceBytes
                : StrictUtf8.GetBytes(detected.Encoding.GetString(sourceBytes.Span));
        }
        catch (DecoderFallbackException) when (encoding is null)
        {
            // A BOM identifies the damaged encoding. Without one, both UTF-8 and
            // Windows-949 have failed, so display as much as possible in UTF-8.
            var bomEncoding = DetectBom(bytes);
            var sourceEncoding = bomEncoding ?? StrictUtf8;
            var preambleLength = bomEncoding?.GetPreamble().Length ?? 0;
            var decoder = (Encoding)sourceEncoding.Clone();
            decoder.DecoderFallback = new DecoderReplacementFallback("\uFFFD");
            utf8Buffer = StrictUtf8.GetBytes(decoder.GetString(bytes.AsSpan(preambleLength)));
            detected = (sourceEncoding, bomEncoding is not null, preambleLength);
            hasDecodingReplacements = true;
        }

        return new DocumentLoadBuffer(
            utf8Buffer,
            detected.Encoding,
            detected.HasBom,
            TextLines.DetectNewLine(utf8Buffer.Span),
            Path.GetFullPath(filePath))
        {
            HasDecodingReplacements = hasDecodingReplacements,
            ReadElapsed = readElapsed,
            DecodeElapsed = timer.Elapsed
        };
    }

    private static async Task<byte[]> ReadEditorFileAsync(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Windows requires the reader to share write access with an existing writer.
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        // Read a finite snapshot even when another process keeps appending to the file.
        var length = stream.Length;
        if (length > Array.MaxLength) throw new IOException("파일이 너무 커서 편집기에 불러올 수 없습니다.");
        var bytes = GC.AllocateUninitializedArray<byte>((int)length);
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    public async Task SaveAsync(DocumentState document, string? filePath = null, CancellationToken cancellationToken = default,
        FileSyncStamp? expectedDestination = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var destination = filePath ?? document.FilePath;
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        var encoding = CreateStrictEncoding(document.Encoding, document.HasByteOrderMark);
        byte[] content;
        try
        {
            var normalizedText = NormalizeNewLines(document.Text, document.NewLine);
            content = encoding.GetBytes(normalizedText);
        }
        catch (EncoderFallbackException exception)
        {
            throw new DocumentEncodingException(
                $"현재 인코딩({document.Encoding.EncodingName})으로 표현할 수 없는 문자가 있습니다.", exception);
        }

        var fullDestination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullDestination)
            ?? throw new IOException("저장할 폴더를 확인할 수 없습니다.");
        var temporaryPath = Path.Combine(
            directory,
            $".{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                if (document.HasByteOrderMark)
                    await stream.WriteAsync(encoding.GetPreamble(), cancellationToken).ConfigureAwait(false);
                await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Recheck after encoding and flushing. Large files may take long enough for another writer to finish.
            if (expectedDestination is { } expected && FileSyncStamp.Read(fullDestination) != expected)
                throw new IOException("저장 중 원본 파일이 변경되었습니다. 디스크의 내용을 확인한 후 다시 저장하세요.");
            File.Move(temporaryPath, fullDestination, overwrite: expectedDestination?.Exists ?? true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch
                {
                    // The original exception is more useful than a temporary-file cleanup failure.
                }
            }
        }

        document.FilePath = fullDestination;
        document.IsModified = false;
    }

    public static (Encoding Encoding, bool HasBom) DetectEncoding(ReadOnlySpan<byte> bytes)
    {
        if (DetectBom(bytes) is { } bomEncoding)
        {
            if (bomEncoding.CodePage == Encoding.UTF8.CodePage)
                StrictUtf8.GetCharCount(bytes[bomEncoding.GetPreamble().Length..]);
            return (bomEncoding, true);
        }

        try
        {
            StrictUtf8.GetCharCount(bytes);
            return (new UTF8Encoding(false, true), false);
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.GetEncoding(949,
                EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback), false);
        }
    }

    private static Encoding? DetectBom(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) return new UTF8Encoding(true, true);
        if (bytes.StartsWith(Encoding.Unicode.Preamble)) return new UnicodeEncoding(false, true, true);
        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble)) return new UnicodeEncoding(true, true, true);
        return null;
    }

    private static (Encoding Encoding, bool HasBom, int PreambleLength) ResolveEncoding(
        ReadOnlySpan<byte> bytes, DocumentEncodingKind? selected)
    {
        if (selected is null)
        {
            var detected = DetectEncoding(bytes);
            return (detected.Encoding, detected.HasBom, detected.HasBom ? detected.Encoding.GetPreamble().Length : 0);
        }

        var encoding = DocumentEncodings.GetEncoding(selected.Value);
        // A UTF-8 BOM describes the input bytes even when the requested save format omits it.
        var preamble = encoding.CodePage == 65001 ? Encoding.UTF8.GetPreamble() : encoding.GetPreamble();
        var preambleLength = preamble.Length > 0 && bytes.StartsWith(preamble) ? preamble.Length : 0;
        if (encoding.CodePage == 65001) encoding.GetCharCount(bytes[preambleLength..]);
        return (encoding, DocumentEncodings.HasBom(selected.Value), preambleLength);
    }

    private static Encoding CreateStrictEncoding(Encoding source, bool emitBom) => source.CodePage switch
    {
        65001 => new UTF8Encoding(emitBom, true),
        1200 => new UnicodeEncoding(false, emitBom, true),
        1201 => new UnicodeEncoding(true, emitBom, true),
        _ => Encoding.GetEncoding(source.CodePage,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback)
    };

    private static string NormalizeNewLines(string text, string newLine)
    {
        if (newLine is not ("\r\n" or "\n" or "\r"))
            throw new ArgumentException("지원하지 않는 줄바꿈 형식입니다.", nameof(newLine));

        if (!text.AsSpan().ContainsAny('\r', '\n') ||
            (newLine == "\n" && !text.Contains('\r')) || (newLine == "\r" && !text.Contains('\n')))
            return text;
        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\r')
            {
                if (index + 1 < text.Length && text[index + 1] == '\n') index++;
                builder.Append(newLine);
            }
            else if (text[index] == '\n')
            {
                builder.Append(newLine);
            }
            else
            {
                builder.Append(text[index]);
            }
        }
        return builder.ToString();
    }
}

public sealed class DocumentEncodingException : Exception
{
    public DocumentEncodingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
