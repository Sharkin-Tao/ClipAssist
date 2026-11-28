using System.Collections.Specialized;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ClipAssist.Infrastructure;

/// <summary>
/// 列表重排时的轻量位移动画（FLIP）：记住上一次布局后每个已实现行的位置，
/// 集合变化并重新布局后，把这些行从旧位置平滑过渡到新位置。
/// 只操作 <see cref="UIElement.RenderTransform"/> 和 <see cref="UIElement.Opacity"/>，
/// 不改动布局尺寸，也不依赖具体数据模型，因此对虚拟化、滚动和拖动都没有影响。
/// </summary>
internal static class ListReorderAnimator
{
    private static readonly TimeSpan MoveDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan AppearDuration = TimeSpan.FromMilliseconds(180);

    // 所有动画共用同一个冻结的缓动实例，避免每次重排都新建 Freezable。
    private static readonly CubicEase Ease = CreateEase();

    private static readonly ConditionalWeakTable<ListBox, Animator> Animators = new();


    /// <summary>为列表挂上重排动画；重复调用不会重复订阅。</summary>
    public static void Attach(ListBox listBox)
    {
        ArgumentNullException.ThrowIfNull(listBox);
        _ = Animators.GetValue(listBox, static list => new Animator(list));
    }

    private static CubicEase CreateEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private sealed class Animator
    {
        private readonly ListBox _list;

        // 容器 → 正在运行的位移。容器在重排时可能被回收，所以按容器本身记录。
        private readonly Dictionary<FrameworkElement, Motion> _motions = new();

        // 上一次布局结束后每个数据项所在的位置。集合变化发生在两次布局之间，
        // 用它作为动画起点，就不必依赖变化发生那一刻容器的排列状态。
        private Dictionary<object, double> _lastPositions = new();

        private Dictionary<object, double>? _pendingPositions;
        private bool _applyScheduled;

        public Animator(ListBox list)
        {
            _list = list;
            list.LayoutUpdated += OnLayoutUpdated;
            list.ItemContainerGenerator.ItemsChanged += OnItemsChanged;
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (!_list.IsVisible || _list.Items.Count == 0)
            {
                return;
            }

            var positions = new Dictionary<object, double>(_lastPositions.Count);

            for (var index = 0; index < _list.Items.Count; index++)
            {
                if (_list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container
                    && _list.Items[index] is { } item)
                {
                    // TranslatePoint 会带上正在运行的位移动画，减掉残余量才是纯布局位置。
                    positions[item] = container.TranslatePoint(default, _list).Y - ResidualOffset(container);
                }
            }

            if (positions.Count > 0)
            {
                _lastPositions = positions;
            }
        }

        private void OnItemsChanged(object? sender, ItemsChangedEventArgs e)
        {
            if (e.Action is not (NotifyCollectionChangedAction.Move
                or NotifyCollectionChangedAction.Add
                or NotifyCollectionChangedAction.Remove))
            {
                return;
            }

            if (_applyScheduled)
            {

                return;
            }

            var snapshot = new Dictionary<object, double>(_lastPositions);

            if (snapshot.Count == 0)
            {
                return;
            }

            _pendingPositions = snapshot;
            _applyScheduled = true;
            _list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Apply));
        }

        private void Apply()
        {
            _applyScheduled = false;
            var snapshot = _pendingPositions;
            _pendingPositions = null;

            if (snapshot is null || snapshot.Count == 0)
            {
                return;
            }

            // 重排后旧容器可能已被回收，顺手清掉它们的动画状态，避免字典长期增长。
            if (_motions.Count > 0)
            {
                var alive = new HashSet<FrameworkElement>();
                for (var index = 0; index < _list.Items.Count; index++)
                {
                    if (_list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
                    {
                        alive.Add(container);
                    }
                }

                foreach (var stale in _motions.Keys.Where(container => !alive.Contains(container)).ToList())
                {
                    stale.RenderTransform = null;
                    _motions.Remove(stale);
                }
            }

            for (var index = 0; index < _list.Items.Count; index++)
            {
                if (_list.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
                {
                    continue;
                }

                var item = _list.Items[index];
                var oldY = 0d;
                var hasOldPosition = item is not null && snapshot.TryGetValue(item, out oldY);

                // 先停掉这段动画，再读取纯布局位置，避免把残余位移算两次。
                ClearMotion(container);

                if (!hasOldPosition)
                {

                    // 新加入的行（通常是新复制的当前记录）：轻微淡入，不做位移。
                    AnimateAppear(container);
                    continue;
                }

                var newY = container.TranslatePoint(default, _list).Y;
                var delta = oldY - newY;


                // 本来就在原位（例如复制已经在顶部的记录）时不需要无意义的位移动画。
                if (Math.Abs(delta) < 0.5)
                {
                    continue;
                }

                AnimateMove(container, delta);
            }

            // 记住新布局位置，供下一次重排作为起点。
            OnLayoutUpdated(null, EventArgs.Empty);
        }

        private void AnimateMove(FrameworkElement container, double delta)
        {
            var transform = new TranslateTransform();
            container.RenderTransform = transform;
            _motions[container] = new Motion(transform, delta, DateTime.UtcNow);

            var animation = new DoubleAnimation(delta, 0, MoveDuration)
            {
                EasingFunction = Ease,
                FillBehavior = FillBehavior.Stop,
            };

            animation.Completed += (_, _) => Complete(container, transform);
            transform.BeginAnimation(TranslateTransform.YProperty, animation);


        }

        private void AnimateAppear(FrameworkElement container)
        {
            var fade = new DoubleAnimation(0, 1, AppearDuration)
            {
                EasingFunction = Ease,
                FillBehavior = FillBehavior.Stop,
            };

            container.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private void Complete(FrameworkElement container, TranslateTransform transform)
        {
            if (_motions.TryGetValue(container, out var current) && ReferenceEquals(current.Transform, transform))
            {
                _motions.Remove(container);
                container.RenderTransform = null;
            }
        }

        private void ClearMotion(FrameworkElement container)
        {
            if (!_motions.Remove(container, out var motion))
            {
                return;
            }

            motion.Transform.BeginAnimation(TranslateTransform.YProperty, null);
            container.RenderTransform = null;
        }

        private double ResidualOffset(FrameworkElement container)
        {
            return _motions.TryGetValue(container, out var motion) ? motion.GetRemaining() : 0;
        }

        private readonly record struct Motion(TranslateTransform Transform, double From, DateTime Started)
        {
            /// <summary>与 220ms CubicEase(EaseOut)、To=0 的动画一致的剩余位移。</summary>
            public double GetRemaining()
            {
                var elapsed = (DateTime.UtcNow - Started).TotalMilliseconds / MoveDuration.TotalMilliseconds;
                if (elapsed <= 0)
                {
                    return From;
                }

                if (elapsed >= 1)
                {
                    return 0;
                }

                var remaining = 1 - elapsed;
                return From * remaining * remaining * remaining;
            }
        }
    }
}