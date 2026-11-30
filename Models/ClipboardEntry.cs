using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ClipAssist.Infrastructure;

namespace ClipAssist.Models;

/// <summary>
/// 一条剪贴板文本记录。
/// CreatedAt 是第一次出现的时间，UpdatedAt 是最近一次出现的时间：
/// 同一段文本再次被复制时，只更新 UpdatedAt 并把记录移到顶部，不新建记录。
/// </summary>
public sealed class ClipboardEntry : INotifyPropertyChanged
{
    private DateTime _updatedAt = DateTime.Now;
    private bool _isPinned;
    private bool _isFavorite;
    private bool _isCurrent;
    private bool _copySucceeded;

    public ClipboardEntry()
    {
        Tags.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasTags));
            OnPropertyChanged(nameof(PrimaryTag));
            OnPropertyChanged(nameof(HasStatus));
        };
    }

    /// <summary>唯一标识。M3 持久化后用它来识别同一条记录。</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>完整文本。搜索、复制、持久化都基于这个字段。</summary>
    // 全文。普通记录直接持有；超大文本落盘后 _text 置空，只保留开头 _head，
    // 需要时再从 blobs 文件按需读取。
    private string? _text = string.Empty;
    private string _head = string.Empty;
    private TextBlobStore? _blobStore;
    private string? _blobRef;
    private int _externalLength;
    private WeakReference<string>? _weakText;
    private (string Term, bool Result)? _searchCache;

    public string Text
    {
        get => Volatile.Read(ref _text) ?? LoadExternalText();
        init => _text = value;
    }

    /// <summary>第一次记录的时间。</summary>
    public DateTime CreatedAt { get; init; } = DateTime.Now;

    /// <summary>
    /// 最近一次复制的时间。重复文本被提升到顶部时会修改它，
    /// 因此这里要触发属性通知，让列表上的时间跟着刷新。
    /// </summary>
    public DateTime UpdatedAt
    {
        get => _updatedAt;
        set
        {
            if (_updatedAt == value)
            {
                return;
            }

            _updatedAt = value;
            OnPropertyChanged(nameof(UpdatedAt));
            OnPropertyChanged(nameof(TimeText));
        }
    }

    /// <summary>列表预览最多保留的字符数。列表只显示一行，更长的部分本来就会被裁掉。</summary>
    public const int PreviewMaxLength = 512;

    private string? _preview;

    /// <summary>
    /// 列表只显示一行：把换行/制表符折叠成空格。
    /// 只截取开头一小段并缓存结果：原实现每次读取都会对整段 Text 做 4 次 Replace，
    /// 遇到几 MB 的超大记录时每次绑定求值都会产生多份整段字符串副本。
    /// 复制、搜索、持久化仍使用完整 Text。
    /// </summary>
    public string Preview => _preview ??= BuildPreview(Volatile.Read(ref _text) ?? _head);

    private static string BuildPreview(string text)
    {
        var length = Math.Min(text.Length, PreviewMaxLength);

        // 不要把代理对（emoji 等）从中间截断。
        if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        var slice = length == text.Length ? text : text[..length];
        return slice
            .Replace("\r\n", " ")
            .Replace('\n', ' ')
            .Replace('\r', ' ')
            .Replace('\t', ' ');
    }

    /// <summary>列表右侧的时间文本（最近一次复制时间）。</summary>
    public string TimeText => UpdatedAt.ToString("MM-dd HH:mm");

    /// <summary>
    /// 置顶状态。置顶记录始终排在普通记录之前，且只能通过右键菜单修改；
    /// 拖动排序不会改变这个值。
    /// </summary>
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value)
            {
                return;
            }

            _isPinned = value;
            OnPropertyChanged(nameof(IsPinned));
            OnPropertyChanged(nameof(HasStatus));
        }
    }

    /// <summary>
    /// 收藏状态。与置顶完全独立，不会因为置顶或拖动而改变。
    /// </summary>
    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
            {
                return;
            }

            _isFavorite = value;
            OnPropertyChanged(nameof(IsFavorite));
            OnPropertyChanged(nameof(HasStatus));
        }
    }

    /// <summary>
    /// 是否对应当前剪贴板中的内容。纯展示状态，不写入 history.json，
    /// 也不参与置顶、收藏等业务规则；同一时间最多一条为 true。
    /// </summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value)
            {
                return;
            }

            _isCurrent = value;
            OnPropertyChanged(nameof(IsCurrent));
        }
    }

    /// <summary>
    /// 双击复制成功后的短暂反馈状态。由界面在约 800ms 后清零，
    /// 只影响右侧图标的显示，不参与排序或持久化。
    /// </summary>
    public bool CopySucceeded
    {
        get => _copySucceeded;
        set
        {
            if (_copySucceeded == value)
            {
                return;
            }

            _copySucceeded = value;
            OnPropertyChanged(nameof(CopySucceeded));
        }
    }

    /// <summary>这条记录关联的自定义标签；业务层保证最多一个。</summary>
    public ObservableCollection<ClipboardTag> Tags { get; } = [];

    public bool HasTags => Tags.Count > 0;

    /// <summary>是否存在任一需要在浮窗左侧展示的状态。</summary>
    public bool HasStatus => HasTags || IsPinned || IsFavorite;

    /// <summary>主窗口和浮窗共用的唯一标签标记；业务层保证最多一个。</summary>
    public ClipboardTag? PrimaryTag => Tags.Count > 0 ? Tags[0] : null;

    /// <summary>UI 自动化/读屏软件读取列表项时使用的内容。</summary>
    public override string ToString() => Preview;

    /// <summary>全文是否已外置到 blobs 文件（此时内存里只有开头一小段）。</summary>
    public bool IsExternal => Volatile.Read(ref _text) is null;

    /// <summary>外置文件引用；未外置时为 null。</summary>
    public string? BlobRef => _blobRef;

    /// <summary>全文字符数；外置后不需要读文件。</summary>
    public int TextLength => Volatile.Read(ref _text)?.Length ?? _externalLength;

    /// <summary>是否有非空白内容。外置记录一定有内容，不需要读文件。</summary>
    public bool HasContent
    {
        get
        {
            var text = Volatile.Read(ref _text);
            return text is null || !string.IsNullOrWhiteSpace(text);
        }
    }

    /// <summary>取文本开头用于预览/落盘的一小段，不会把代理对从中间截断。</summary>
    public static string TakeHead(string text)
    {
        if (text.Length <= PreviewMaxLength)
        {
            return text;
        }

        var length = PreviewMaxLength;
        if (char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        return text[..length];
    }

    /// <summary>
    /// 忽略大小写的包含判断。外置记录按块流式搜索文件，结果按关键词缓存一次，
    /// 主窗口和浮窗各自过滤时不会重复读盘。
    /// </summary>
    public bool ContainsText(string term)
    {
        if (term.Length == 0)
        {
            return true;
        }

        var text = Volatile.Read(ref _text);
        if (text is not null)
        {
            return text.Contains(term, StringComparison.OrdinalIgnoreCase);
        }

        if (_searchCache is { } cache && string.Equals(cache.Term, term, StringComparison.Ordinal))
        {
            return cache.Result;
        }

        var found = _blobStore is not null && _blobRef is not null && _blobStore.Contains(_blobRef, term);
        _searchCache = (term, found);
        return found;
    }

    /// <summary>与给定文本逐字比较（区分大小写）。长度不同直接返回 false；外置记录流式比较文件。</summary>
    public bool TextEquals(string? other)
    {
        if (other is null)
        {
            return false;
        }

        var text = Volatile.Read(ref _text);
        if (text is not null)
        {
            return string.Equals(text, other, StringComparison.Ordinal);
        }

        return other.Length == _externalLength
            && _blobStore is not null
            && _blobRef is not null
            && _blobStore.ContentEquals(_blobRef, other);
    }

    /// <summary>落盘用的存储形态：外置记录给出开头+引用，普通记录给出全文。</summary>
    internal void GetStorageForm(out string text, out string? blobRef, out int length)
    {
        var current = Volatile.Read(ref _text);
        if (current is not null)
        {
            text = current;
            blobRef = null;
            length = 0;
            return;
        }

        text = _head;
        blobRef = _blobRef;
        length = _externalLength;
    }

    /// <summary>全文已写入 blobs 文件后调用：释放内存中的全文，只保留开头。</summary>
    internal void Externalize(TextBlobStore store, string blobRef)
    {
        var text = Volatile.Read(ref _text);
        if (text is null)
        {
            return;
        }

        _head = TakeHead(text);
        _ = Preview; // 先缓存预览，之后不再需要全文。
        _blobStore = store;
        _blobRef = blobRef;
        _externalLength = text.Length;
        Volatile.Write(ref _text, null);
    }

    /// <summary>从 history.json 加载外置记录：不读取全文，只恢复开头和引用。</summary>
    internal void InitExternal(TextBlobStore store, string blobRef, int length, string head)
    {
        _head = head;
        _preview = BuildPreview(head);
        _blobStore = store;
        _blobRef = blobRef;
        _externalLength = length;
        Volatile.Write(ref _text, null);
    }

    private string LoadExternalText()
    {
        // 弱引用缓存：连续复制两次不重复读盘，但不会让几 MB 的全文常驻内存。
        if (_weakText is { } weak && weak.TryGetTarget(out var cached))
        {
            return cached;
        }

        var loaded = _blobStore is not null && _blobRef is not null
            ? _blobStore.Read(_blobRef)
            : null;

        if (loaded is null)
        {
            // 文件丢失时返回空串：复制会提示“没有可复制的文本”，绝不把截断内容当成全文。
            return string.Empty;
        }

        _weakText = new WeakReference<string>(loaded);
        return loaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}