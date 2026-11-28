using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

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
    public string Text { get; init; } = string.Empty;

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

    /// <summary>列表只显示一行：把换行/制表符折叠成空格。</summary>
    public string Preview => Text
        .Replace("\r\n", " ")
        .Replace('\n', ' ')
        .Replace('\r', ' ')
        .Replace('\t', ' ');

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

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}