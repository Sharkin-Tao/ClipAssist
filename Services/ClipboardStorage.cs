using System.IO;
using System.Runtime;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClipAssist.Infrastructure;
using ClipAssist.Localization;

namespace ClipAssist.Services;

/// <summary>
/// 写进 JSON 文件的一条记录。
/// 单独定义而不直接序列化 ClipboardEntry，是为了不把 Preview、TimeText
/// 这类“界面用的计算属性”也写进文件。
/// 新增的状态字段带默认值，旧版本文件缺少这些字段时按普通、未收藏加载。
/// </summary>
public sealed record StoredEntry(
    Guid Id,
    string Text,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    bool IsPinned = false,
    bool IsFavorite = false,
    List<Guid>? TagIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TextRef = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int TextLength = 0)
{
    /// <summary>
    /// 这条快照对应的内存记录，不写入文件。保存成功后据此释放已落盘的超大文本。
    /// 外置记录的 Text 只是开头一小段，完整文本在 TextRef 指向的 blobs 文件里。
    /// </summary>
    [JsonIgnore]
    internal ClipAssist.Models.ClipboardEntry? Source { get; init; }
}

/// <summary>读取结果：记录 + 需要提示用户的问题（正常时为 null）。</summary>
public sealed record LoadResult(IReadOnlyList<StoredEntry> Entries, string? Warning);

/// <summary>
/// 历史记录的本地 JSON 读写。
/// 默认位置：%APPDATA%\ClipAssist\history.json（纯本地，不发起任何网络请求）。
///
/// 防损坏策略：
/// 1. 先写 history.json.tmp，再原子替换为 history.json，避免中途退出留下半个文件；
/// 2. 文件损坏时改名成 history.json.bad-时间戳 保留现场，然后从空历史开始；
/// 3. 读取失败只返回提示，不删除用户数据。
/// </summary>
public sealed class ClipboardStorage
{
    public const string DefaultFolderName = AppPaths.AppFolderName;
    public const string FileName = AppPaths.HistoryFileName;

    private readonly object _saveSync = new();
    private long _lastSavedSequence = -1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        // 历史文件每次变化都整体重写，不缩进可明显减小体积与写盘量；读取端不依赖缩进。
        // 宽松转义：默认编码器会把中文等非 ASCII 字符写成 \uXXXX（每字 6 字节），改后按 UTF-8 原样写出（每字 3 字节）；读取端两种写法都兼容。
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public ClipboardStorage(string? directoryPath = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directoryPath)
            ? AppPaths.GetDataDirectory()
            : directoryPath;

        FilePath = Path.Combine(DirectoryPath, FileName);
        Blobs = new TextBlobStore(Path.Combine(DirectoryPath, AppPaths.BlobsFolderName));
    }

    public string DirectoryPath { get; }

    public string FilePath { get; }

    /// <summary>超大文本的外置存储（数据目录下的 blobs 文件夹）。</summary>
    public TextBlobStore Blobs { get; }

    public LoadResult Load()
    {
        if (!File.Exists(FilePath))
        {
            return new LoadResult(Array.Empty<StoredEntry>(), null);
        }

        try
        {
            using var stream = File.OpenRead(FilePath);
            var entries = JsonSerializer.Deserialize<List<StoredEntry>>(stream, JsonOptions);

            if (entries is null)
            {
                return new LoadResult(Array.Empty<StoredEntry>(), L.Get("Storage.HistoryEmptyWarning"));
            }

            return new LoadResult(entries, null);
        }
        catch (JsonException)
        {
            return HandleCorruptFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LoadResult(Array.Empty<StoredEntry>(), L.Format("Storage.HistoryReadFailed", ex.Message));
        }
    }

    /// <summary>
    /// 保存全部记录。调用方保证 entries 已经是固定快照，
    /// 这样后台线程序列化时不会被界面线程同时修改。
    /// </summary>
    public void Save(IReadOnlyList<StoredEntry> entries) =>
        SaveCore(entries, sequence: null);

    /// <summary>
    /// 带顺序号的保存。关机清理写入后，仍在排队的旧快照会因顺序号更小而跳过，
    /// 避免进程退出前用旧历史覆盖刚完成的清理结果。
    /// </summary>
    public void Save(IReadOnlyList<StoredEntry> entries, long sequence) =>
        SaveCore(entries, sequence);

    private void SaveCore(IReadOnlyList<StoredEntry> entries, long? sequence)
    {
        ArgumentNullException.ThrowIfNull(entries);

        lock (_saveSync)
        {
            if (sequence is { } requested && requested < _lastSavedSequence)
            {
                return;
            }

            Directory.CreateDirectory(DirectoryPath);

            var payload = ExternalizeLargeTexts(entries, out var externalized, out var keepBlobs);

            var tempPath = FilePath + ".tmp";

            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, payload, JsonOptions);
                // 把缓冲区真正刷到磁盘，降低断电导致文件不完整的概率。
                stream.Flush(flushToDisk: true);
            }

            // 同卷内“重命名覆盖”是原子操作：读者要么看到旧文件，要么看到新文件，
            // 不会看到写了一半的内容。这里不用 File.Replace，因为它在部分环境
            // （受控目录、某些同步盘）会因权限被拒绝而失败。
            File.Move(tempPath, FilePath, overwrite: true);

            CompleteExternalization(entries, payload, externalized, keepBlobs);

            if (sequence is { } saved)
            {
                _lastSavedSequence = saved;
            }
        }
    }

    /// <summary>
    /// 把超过阈值的文本写成 blobs 文件，返回“只带开头和引用”的快照。
    /// 先写 blob、后写 history.json：任何时刻 history.json 引用的文件都已经存在。
    /// 含孤立代理项等无法逐字编码的文本保持内联，保证不改写用户数据。
    /// </summary>
    private IReadOnlyList<StoredEntry> ExternalizeLargeTexts(
        IReadOnlyList<StoredEntry> entries,
        out List<StoredEntry> externalized,
        out HashSet<string> keep)
    {
        externalized = new List<StoredEntry>();
        keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<StoredEntry>? rewritten = null;

        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (entry.TextRef is not null)
            {
                keep.Add(entry.TextRef);
                continue;
            }

            var text = entry.Text;
            if (text.Length < TextBlobStore.ThresholdChars)
            {
                continue;
            }

            var blobRef = TextBlobStore.RefFor(entry.Id);
            try
            {
                if (!Blobs.Exists(blobRef))
                {
                    Blobs.Write(blobRef, text);
                }
            }
            catch (ArgumentException)
            {
                continue;
            }

            rewritten ??= new List<StoredEntry>(entries);
            rewritten[index] = entry with
            {
                Text = ClipAssist.Models.ClipboardEntry.TakeHead(text),
                TextRef = blobRef,
                TextLength = text.Length,
            };
            keep.Add(blobRef);
            externalized.Add(entry);
        }

        return rewritten ?? entries;
    }

    /// <summary>
    /// history.json 写入成功之后：释放内存里已落盘的全文、清理不再被引用的 blobs 文件。
    /// 这里的任何失败都不影响本次保存结果（数据已经安全落盘）。
    /// </summary>
    private void CompleteExternalization(
        IReadOnlyList<StoredEntry> original,
        IReadOnlyList<StoredEntry> payload,
        List<StoredEntry> externalized,
        HashSet<string> keep)
    {
        try
        {
            foreach (var entry in externalized)
            {
                entry.Source?.Externalize(Blobs, TextBlobStore.RefFor(entry.Id));
            }

            // 调用方传入的是可变快照时，换成只带开头的版本，让全文字符串没有其他引用。
            if (!ReferenceEquals(original, payload) &&
                original is IList<StoredEntry> { IsReadOnly: false } mutable)
            {
                for (var index = 0; index < payload.Count; index++)
                {
                    mutable[index] = payload[index];
                }
            }

            Blobs.DeleteExcept(keep);

            if (externalized.Count > 0)
            {
                // 刚释放了几 MB 的大对象，压缩一次大对象堆让常驻内存立刻回落。
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            }
        }
        catch (Exception)
        {
        }
    }

    private LoadResult HandleCorruptFile()
    {
        var backupPath = TryBackupCorruptFile();

        var message = backupPath is null
            ? L.Get("Storage.HistoryCorrupt")
            : L.Format("Storage.HistoryCorruptBackup", Path.GetFileName(backupPath));

        return new LoadResult(Array.Empty<StoredEntry>(), message);
    }

    /// <summary>把损坏的文件改名保留，方便以后排查；改名失败也不影响程序继续运行。</summary>
    private string? TryBackupCorruptFile()
    {
        try
        {
            var backupPath = FilePath + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Move(FilePath, backupPath);
            return backupPath;
        }
        catch (Exception)
        {
            return null;
        }
    }
}