using System.IO;
using System.Text;

namespace ClipAssist.Infrastructure;

/// <summary>
/// 超大文本的外置存储：每条记录一个 blobs\&lt;id&gt;.txt（UTF-8，无 BOM）。
/// history.json 只保留开头一小段和文件引用，避免每次保存都重写几 MB 文本，
/// 也避免这些文本常驻内存；复制、搜索、重复判断时才按需读取。
///
/// 文件写入先写 .tmp 再原子替换；读取、比较、搜索都按块流式处理，不会再分配一份整段字符串。
/// </summary>
public sealed class TextBlobStore
{
    /// <summary>字符数达到该值的文本才会被外置；普通记录仍完整保存在 history.json 中。</summary>
    public const int ThresholdChars = 256 * 1024;

    private const int ChunkChars = 32 * 1024;
    private const int RefLength = 36; // 32 位十六进制 Guid + ".txt"

    // 严格模式：遇到孤立代理项直接抛 ArgumentException，调用方据此保留内联存储，保证文本逐字不变。
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public TextBlobStore(string directoryPath)
    {
        DirectoryPath = directoryPath ?? throw new ArgumentNullException(nameof(directoryPath));
    }

    public string DirectoryPath { get; }

    public static string RefFor(Guid id) => id.ToString("N") + ".txt";

    /// <summary>引用必须是“32 位十六进制 + .txt”，防止损坏的 JSON 把路径指到数据目录之外。</summary>
    public static bool IsValidRef(string? blobRef)
    {
        if (blobRef is null || blobRef.Length != RefLength ||
            !blobRef.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (var i = 0; i < 32; i++)
        {
            if (!Uri.IsHexDigit(blobRef[i]))
            {
                return false;
            }
        }

        return true;
    }

    public bool Exists(string? blobRef) =>
        IsValidRef(blobRef) && File.Exists(PathOf(blobRef!));

    public void Write(string blobRef, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var path = PathOf(blobRef);
        var temp = path + ".tmp";
        Directory.CreateDirectory(DirectoryPath);

        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(stream, StrictUtf8, ChunkChars * 2, leaveOpen: true))
                {
                    writer.Write(text);
                }

                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception)
            {
            }

            throw;
        }
    }

    /// <summary>读取全文；文件缺失或无法读取时返回 null。</summary>
    public string? Read(string blobRef)
    {
        try
        {
            return File.ReadAllText(PathOf(blobRef), Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>流式判断全文是否包含关键词（忽略大小写），不会把整段文本读进内存。</summary>
    public bool Contains(string blobRef, string term)
    {
        if (term.Length == 0)
        {
            return true;
        }

        try
        {
            using var reader = new StreamReader(PathOf(blobRef), Encoding.UTF8);
            var buffer = new char[Math.Max(ChunkChars, term.Length * 2)];
            var carry = 0;

            int read;
            while ((read = reader.Read(buffer, carry, buffer.Length - carry)) > 0)
            {
                var total = carry + read;
                if (buffer.AsSpan(0, total).IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }

                // 保留末尾 term.Length - 1 个字符，覆盖跨块边界的匹配。
                carry = Math.Min(term.Length - 1, total);
                buffer.AsSpan(total - carry, carry).CopyTo(buffer);
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>流式比较文件内容与给定文本是否逐字相同。</summary>
    public bool ContentEquals(string blobRef, string text)
    {
        try
        {
            using var reader = new StreamReader(PathOf(blobRef), Encoding.UTF8);
            var buffer = new char[ChunkChars];
            var position = 0;

            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (position + read > text.Length ||
                    !buffer.AsSpan(0, read).SequenceEqual(text.AsSpan(position, read)))
                {
                    return false;
                }

                position += read;
            }

            return position == text.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>删除不在 keep 里的外置文件和遗留的 .tmp；只处理符合命名规则的文件，绝不碰其他文件。</summary>
    public void DeleteExcept(HashSet<string> keep)
    {
        try
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(DirectoryPath))
            {
                var name = Path.GetFileName(file);
                var isTemp = name.EndsWith(".txt.tmp", StringComparison.OrdinalIgnoreCase);
                var isBlob = IsValidRef(name);
                if (!isTemp && !isBlob)
                {
                    continue;
                }

                if (isBlob && keep.Contains(name))
                {
                    continue;
                }

                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 删不掉就留到下一次保存再清理。
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string PathOf(string blobRef)
    {
        if (!IsValidRef(blobRef))
        {
            throw new ArgumentException("Invalid blob reference.", nameof(blobRef));
        }

        return Path.Combine(DirectoryPath, blobRef);
    }
}
