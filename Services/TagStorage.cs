using System.IO;
using System.Text.Json;
using ClipAssist.Infrastructure;
using ClipAssist.Localization;

namespace ClipAssist.Services;

public sealed record StoredTag(
    Guid Id,
    string Name,
    string IconKey,
    string ColorHex,
    DateTime CreatedAt);

public sealed record TagLoadResult(IReadOnlyList<StoredTag> Tags, string? Warning);

/// <summary>
/// 自定义标签定义的本地 JSON 读写。标签与历史记录分开保存：
/// 历史文件只保存标签 ID，标签定义保存在 tags.json，删除历史不会误删标签。
/// </summary>
public sealed class TagStorage
{
    public const string FileName = AppPaths.TagFileName;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public TagStorage(string? directoryPath = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directoryPath)
            ? AppPaths.GetDataDirectory()
            : directoryPath;

        FilePath = Path.Combine(DirectoryPath, FileName);
    }

    public string DirectoryPath { get; }

    public string FilePath { get; }

    public TagLoadResult Load()
    {
        if (!File.Exists(FilePath))
        {
            return new TagLoadResult(Array.Empty<StoredTag>(), null);
        }

        try
        {
            using var stream = File.OpenRead(FilePath);
            var tags = JsonSerializer.Deserialize<List<StoredTag>>(stream, JsonOptions);
            if (tags is null)
            {
                return new TagLoadResult(Array.Empty<StoredTag>(), L.Get("Tag.EmptyFile"));
            }

            return new TagLoadResult(tags, null);
        }
        catch (JsonException)
        {
            return HandleCorruptFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new TagLoadResult(Array.Empty<StoredTag>(), L.Format("Tag.ReadFailed", ex.Message));
        }
    }

    public bool TrySave(IReadOnlyList<StoredTag> tags, out string? error)
    {
        ArgumentNullException.ThrowIfNull(tags);
        error = null;

        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var tempPath = FilePath + ".tmp";

            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, tags, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    private TagLoadResult HandleCorruptFile()
    {
        var backupPath = TryBackupCorruptFile();
        var message = backupPath is null
            ? L.Get("Tag.CorruptNoBackup")
            : L.Format("Tag.CorruptBackup", Path.GetFileName(backupPath));

        return new TagLoadResult(Array.Empty<StoredTag>(), message);
    }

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