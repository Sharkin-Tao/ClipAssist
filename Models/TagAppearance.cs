using System.Windows.Media;

namespace ClipAssist.Models;

public sealed record TagIconOption(string Key, string Glyph, string Label);

public static class TagIcons
{
    public const string DefaultKey = "tag";

    public static IReadOnlyList<TagIconOption> All { get; } =
    [
        new("tag", "\uE8EC", "标签"),
        new("bookmark", "\uE8A4", "书签"),
        new("star", "\uE734", "星标"),
        new("code", "\uE943", "代码"),
        new("terminal", "\uE756", "终端"),
        new("document", "\uE8A5", "文档"),
        new("folder", "\uE8B7", "文件夹"),
        new("link", "\uE71B", "链接"),
        new("picture", "\uE8B9", "图片"),
        new("music", "\uE8D6", "音乐"),
        new("video", "\uE714", "视频"),
        new("mail", "\uE715", "邮件"),
        new("contact", "\uE77B", "联系人"),
        new("briefcase", "\uE821", "工作"),
        new("book", "\uE82D", "笔记"),
        new("cart", "\uE7BF", "购物"),
        new("bolt", "\uE945", "灵感"),
        new("globe", "\uE774", "网页"),
    ];

    public static string NormalizeKey(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            foreach (var option in All)
            {
                if (string.Equals(option.Key, key.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return option.Key;
                }
            }
        }

        return DefaultKey;
    }

    public static string GetGlyph(string? key)
    {
        var normalized = NormalizeKey(key);
        foreach (var option in All)
        {
            if (option.Key == normalized)
            {
                return option.Glyph;
            }
        }

        return "\uE8EC";
    }
}

public sealed class TagColorOption
{
    public TagColorOption(string key, string label, string hex)
    {
        Key = key;
        Label = label;
        Hex = hex;
        Brush = TagPalette.CreateBrush(hex);
    }

    public string Key { get; }

    public string Label { get; }

    public string Hex { get; }

    public Brush Brush { get; }
}

public static class TagPalette
{
    public const string DefaultHex = "#2563EB";

    // 比旧版更鲜明的预设色板；旧标签保存的十六进制值不受影响。
    public static IReadOnlyList<TagColorOption> All { get; } =
    [
        new("blue", "蓝色", "#2563EB"),
        new("cyan", "青色", "#0891B2"),
        new("green", "绿色", "#16A34A"),
        new("yellow", "黄色", "#CA8A04"),
        new("orange", "橙色", "#EA580C"),
        new("red", "红色", "#DC2626"),
        new("pink", "粉色", "#DB2777"),
        new("purple", "紫色", "#7C3AED"),
        new("gray", "灰色", "#64748B"),
    ];

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DefaultHex;
        }

        var text = value.Trim();
        if (!text.StartsWith('#'))
        {
            text = "#" + text;
        }

        if (text.Length != 7)
        {
            return DefaultHex;
        }

        try
        {
            var color = (Color)ColorConverter.ConvertFromString(text);
            return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }
        catch (FormatException)
        {
            return DefaultHex;
        }
        catch (NotSupportedException)
        {
            return DefaultHex;
        }
    }

    public static Brush CreateBrush(string? value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Normalize(value)));
        brush.Freeze();
        return brush;
    }

    public static TagColorOption Find(string? hex)
    {
        var normalized = Normalize(hex);
        foreach (var option in All)
        {
            if (string.Equals(option.Hex, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return option;
            }
        }

        return All[0];
    }
}