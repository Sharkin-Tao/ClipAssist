using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ClipAssist.Controls;

/// <summary>
/// 带最小滑块长度的 <see cref="Track"/>。
///
/// 原生 Track 在 ArrangeOverride 里按 viewport/extent 直接排滑块长度，并且忽略
/// Thumb 的 MinHeight/MinWidth；当历史记录很多时按比例算出的滑块会缩到几个像素，
/// 既难点中也不好看。这里只重写排列：
///   • 滑块长度 = max(MinThumbLength, 视口比例 × 轨道长度)；
///   • 滑块位置 = 滚动比例 × 可用行程（轨道长度 − 滑块长度）。
/// 因为位置按“可用行程”映射，滑块在首尾会完整落在轨道内，不会溢出或压到别的界面；
/// 拖动、滚轮、点击轨道、键盘翻页仍由原生 Track/ScrollBar 处理，滚动接口不变。
///
/// 注意：不要用 Thumb 的 MinHeight 来实现同样效果——Track 排布时会覆盖它，
/// 且 Thumb 变长后 Track 仍按旧比例算位置，首尾会溢出轨道。
///
/// 另外必须重写 <see cref="ValueFromDistance"/> / <see cref="ValueFromPoint"/>：
/// ScrollBar 拖动滑块时通过这两个方法把像素位移换算成滚动值，原生实现依赖 Track
/// 在 ArrangeOverride 里写入的私有 Density / ThumbCenterOffset 字段；本类接管排列后
/// 那两个字段不会被更新（值为 NaN），不重写会导致“拖动滑块完全没反应”。
/// </summary>
public sealed class MinThumbTrack : Track
{
    /// <summary>滑块沿轨道方向的最小长度（DIP）。</summary>
    public static readonly DependencyProperty MinThumbLengthProperty = DependencyProperty.Register(
        nameof(MinThumbLength),
        typeof(double),
        typeof(MinThumbTrack),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsArrange));

    public double MinThumbLength
    {
        get => (double)GetValue(MinThumbLengthProperty);
        set => SetValue(MinThumbLengthProperty, value);
    }

    // 每像素对应的滚动值。由 ArrangeOverride 按“可用行程”计算，供拖动换算使用。
    private double _density = double.NaN;

    // 滑块中心相对轨道起点的偏移，供 ValueFromPoint 使用。
    private double _thumbCenterOffset = double.NaN;

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (Thumb is null)
        {
            return base.ArrangeOverride(arrangeSize);
        }

        var vertical = Orientation == Orientation.Vertical;
        var trackLength = vertical ? arrangeSize.Height : arrangeSize.Width;
        if (double.IsNaN(trackLength) || trackLength <= 0)
        {
            return base.ArrangeOverride(arrangeSize);
        }

        var thumbLength = CalculateThumbLength(trackLength);
        var offset = CalculateThumbOffset(trackLength, thumbLength);

        if (vertical)
        {
            ArrangeVertical(arrangeSize, offset, thumbLength, trackLength);
        }
        else
        {
            ArrangeHorizontal(arrangeSize, offset, thumbLength, trackLength);
        }

        var travel = Math.Max(0.0, trackLength - thumbLength);
        var range = Math.Max(0.0, Maximum - Minimum);
        _density = travel > 0 ? range / travel : 0.0;
        _thumbCenterOffset = offset + (thumbLength * 0.5);

        return arrangeSize;
    }

    /// <summary>
    /// 把像素位移换算成滚动值增量。与原生实现保持同样的方向约定
    /// （垂直方向向上移动为负位移、对应值减小）。
    /// </summary>
    public override double ValueFromDistance(double horizontal, double vertical)
    {
        if (double.IsNaN(_density))
        {
            return base.ValueFromDistance(horizontal, vertical);
        }

        var scale = IsDirectionReversed ? -1.0 : 1.0;
        return Orientation == Orientation.Horizontal
            ? scale * horizontal * _density
            : -1.0 * scale * vertical * _density;
    }

    /// <summary>
    /// 把轨道坐标系里的点换算成滚动值（Shift+点击、右键“滚动到此”使用）。
    /// </summary>
    public override double ValueFromPoint(Point pt)
    {
        if (double.IsNaN(_thumbCenterOffset) || double.IsNaN(_density))
        {
            return base.ValueFromPoint(pt);
        }

        var value = Orientation == Orientation.Horizontal
            ? Value + ValueFromDistance(pt.X - _thumbCenterOffset, pt.Y - (RenderSize.Height * 0.5))
            : Value + ValueFromDistance(pt.X - (RenderSize.Width * 0.5), pt.Y - _thumbCenterOffset);

        return Math.Max(Minimum, Math.Min(Maximum, value));
    }

    private double CalculateThumbLength(double trackLength)
    {
        var range = Maximum - Minimum;
        var viewport = ViewportSize;

        // 没有可滚动区域或视口尚未测量时，让滑块占满轨道（与原生行为一致）。
        var ratio = range <= 0 || viewport <= 0 ? 1.0 : viewport / (range + viewport);
        ratio = Math.Clamp(ratio, 0.0, 1.0);

        var minLength = Math.Clamp(MinThumbLength, 0.0, trackLength);
        return Math.Clamp(ratio * trackLength, minLength, trackLength);
    }

    private double CalculateThumbOffset(double trackLength, double thumbLength)
    {
        var range = Maximum - Minimum;
        if (range <= 0)
        {
            return 0;
        }

        var fraction = Math.Clamp((Value - Minimum) / range, 0.0, 1.0);
        return (trackLength - thumbLength) * fraction;
    }

    private void ArrangeVertical(Size arrangeSize, double offset, double thumbLength, double trackLength)
    {
        var width = arrangeSize.Width;

        DecreaseRepeatButton?.Arrange(new Rect(0, 0, width, offset));
        Thumb!.Arrange(new Rect(0, offset, width, thumbLength));

        var increaseLength = Math.Max(0, trackLength - offset - thumbLength);
        IncreaseRepeatButton?.Arrange(new Rect(0, offset + thumbLength, width, increaseLength));
    }

    private void ArrangeHorizontal(Size arrangeSize, double offset, double thumbLength, double trackLength)
    {
        var height = arrangeSize.Height;

        DecreaseRepeatButton?.Arrange(new Rect(0, 0, offset, height));
        Thumb!.Arrange(new Rect(offset, 0, thumbLength, height));

        var increaseLength = Math.Max(0, trackLength - offset - thumbLength);
        IncreaseRepeatButton?.Arrange(new Rect(offset + thumbLength, 0, increaseLength, height));
    }
}