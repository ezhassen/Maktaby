using System.Text.Json.Serialization;

namespace Maktaby.Core.Models;

/// <summary>
/// Per-box appearance overrides. Every property is nullable: <c>null</c> always means
/// "inherit the application default" (see <c>UserSettings.DefaultBox*</c>). Stored on the
/// owning <see cref="DesktopItemContainer"/> (see <see cref="DesktopItemContainer.Style"/>);
/// linked boxes compile their effective style from the root container's instance.
/// </summary>
public sealed class BoxStyleSettings
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BoxTitlePosition? TitlePosition { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Theme { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackColor { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ForeColor { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BorderColor { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TitleBarBackColor { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TitleBarForeColor { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BorderThickness { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TitleBarColorsSameAsBox { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Transparency { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BlurRadius { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BackdropDim { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackgroundImage { get; set; }

    /// <summary>
    /// Returns a new merged style from a root-to-leaf chain: a non-null (or non-whitespace string)
    /// child value overrides the inherited one; null/whitespace falls through to the parent.
    /// Returns null when no override remains.
    /// </summary>
    public static BoxStyleSettings? Merge(IEnumerable<BoxStyleSettings?> stylesFromRootToLeaf)
    {
        var merged = new BoxStyleSettings();
        foreach (var style in stylesFromRootToLeaf)
        {
            if (style is null)
            {
                continue;
            }

            if (style.TitlePosition is not null) merged.TitlePosition = style.TitlePosition;
            if (!string.IsNullOrWhiteSpace(style.Theme)) merged.Theme = style.Theme;
            if (!string.IsNullOrWhiteSpace(style.BackColor)) merged.BackColor = style.BackColor;
            if (!string.IsNullOrWhiteSpace(style.ForeColor)) merged.ForeColor = style.ForeColor;
            if (!string.IsNullOrWhiteSpace(style.BorderColor)) merged.BorderColor = style.BorderColor;
            if (!string.IsNullOrWhiteSpace(style.TitleBarBackColor)) merged.TitleBarBackColor = style.TitleBarBackColor;
            if (!string.IsNullOrWhiteSpace(style.TitleBarForeColor)) merged.TitleBarForeColor = style.TitleBarForeColor;
            if (style.BorderThickness is not null) merged.BorderThickness = style.BorderThickness;
            if (style.TitleBarColorsSameAsBox is not null) merged.TitleBarColorsSameAsBox = style.TitleBarColorsSameAsBox;
            if (style.Transparency is not null) merged.Transparency = style.Transparency;
            if (style.BlurRadius is not null) merged.BlurRadius = style.BlurRadius;
            if (style.BackdropDim is not null) merged.BackdropDim = style.BackdropDim;
            if (!string.IsNullOrWhiteSpace(style.BackgroundImage)) merged.BackgroundImage = style.BackgroundImage;
        }

        return merged.IsEmpty ? null : merged;
    }

    /// <summary>True when no override is set (equivalent to no per-box style at all).</summary>
    [JsonIgnore]
    public bool IsEmpty =>
        TitlePosition is null &&
        string.IsNullOrWhiteSpace(Theme) &&
        string.IsNullOrWhiteSpace(BackColor) &&
        string.IsNullOrWhiteSpace(ForeColor) &&
        string.IsNullOrWhiteSpace(BorderColor) &&
        string.IsNullOrWhiteSpace(TitleBarBackColor) &&
        string.IsNullOrWhiteSpace(TitleBarForeColor) &&
        BorderThickness is null &&
        TitleBarColorsSameAsBox is null &&
        Transparency is null &&
        BlurRadius is null &&
        BackdropDim is null &&
        string.IsNullOrWhiteSpace(BackgroundImage);

    /// <summary>Deep copy of every override (used when copying or materializing a linked style).</summary>
    public BoxStyleSettings Clone() => new()
    {
        TitlePosition = TitlePosition,
        Theme = Theme,
        BackColor = BackColor,
        ForeColor = ForeColor,
        BorderColor = BorderColor,
        TitleBarBackColor = TitleBarBackColor,
        TitleBarForeColor = TitleBarForeColor,
        BorderThickness = BorderThickness,
        TitleBarColorsSameAsBox = TitleBarColorsSameAsBox,
        Transparency = Transparency,
        BlurRadius = BlurRadius,
        BackdropDim = BackdropDim,
        BackgroundImage = BackgroundImage,
    };

    /// <summary>Replaces every field of this instance with the values of <paramref name="other"/>.</summary>
    public void CopyFrom(BoxStyleSettings? other)
    {
        if (other is null)
        {
            TitlePosition = null;
            Theme = null;
            BackColor = null;
            ForeColor = null;
            BorderColor = null;
            TitleBarBackColor = null;
            TitleBarForeColor = null;
            BorderThickness = null;
            TitleBarColorsSameAsBox = null;
            Transparency = null;
            BlurRadius = null;
            BackdropDim = null;
            BackgroundImage = null;
            return;
        }

        TitlePosition = other.TitlePosition;
        Theme = other.Theme;
        BackColor = other.BackColor;
        ForeColor = other.ForeColor;
        BorderColor = other.BorderColor;
        TitleBarBackColor = other.TitleBarBackColor;
        TitleBarForeColor = other.TitleBarForeColor;
        BorderThickness = other.BorderThickness;
        TitleBarColorsSameAsBox = other.TitleBarColorsSameAsBox;
        Transparency = other.Transparency;
        BlurRadius = other.BlurRadius;
        BackdropDim = other.BackdropDim;
        BackgroundImage = other.BackgroundImage;
    }
}
