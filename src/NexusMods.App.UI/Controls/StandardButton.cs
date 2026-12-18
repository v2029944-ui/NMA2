using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using NexusMods.UI.Sdk.Icons;

namespace NexusMods.App.UI.Controls;

/// <summary>
/// A (Nexus Mods) Standard Button control.
/// </summary>
[TemplatePart("PART_LeftIcon", typeof(UnifiedIcon))]
[TemplatePart("PART_RightIcon", typeof(UnifiedIcon))]
[TemplatePart("PART_Label", typeof(TextBlock))]
[TemplatePart("PART_PremiumIcon", typeof(UnifiedIcon))]
public class StandardButton : Button
{
    #region Enums

    /// <summary>
    /// Defines what icons are shown on a <see cref="StandardButton"/>.
    /// </summary>
    public enum ShowIconOptions
    {
        /// <summary>
        /// No icon is displayed (Default).
        /// </summary>
        None,

        /// <summary>
        /// Icon is displayed on the left.
        /// </summary>
        Left,

        /// <summary>
        /// Icon is displayed on the right.
        /// </summary>
        Right,

        /// <summary>
        /// Icons are displayed on both sides.
        /// </summary>
        Both,

        /// <summary>
        /// Single icon is displayed with zero padding and no label.
        /// </summary>
        IconOnly,
    }

    /// <summary>
    /// Defines the sizes of a <see cref="StandardButton"/>.
    /// </summary>
    public enum Sizes
    {
        /// <summary>
        /// Small size. (Default)
        /// </summary>
        Small,

        /// <summary>
        /// Medium size.
        /// </summary>
        Medium,

        /// <summary>
        /// Toolbar size.
        /// </summary>
        Toolbar,
    }

    /// <summary>
    /// Defines the types of a <see cref="StandardButton"/>.
    /// </summary>
    public enum Types
    {
        /// <summary>
        /// Tertiary type. (Default)
        /// </summary>
        Tertiary,

        /// <summary>
        /// Primary type.
        /// </summary>
        Primary,

        /// <summary>
        /// Secondary type.
        /// </summary>
        Secondary,
    }

    /// <summary>
    /// Defines the fill options of a <see cref="StandardButton"/>.
    /// </summary>
    public enum Fills
    {
        /// <summary>
        /// Weak fill (translucent). (Default)
        /// </summary>
        Weak,

        /// <summary>
        /// No fill.
        /// </summary>
        None,

        /// <summary>
        /// Strong fill.
        /// </summary>
        Strong,

        /// <summary>
        /// Weak fill (alternative).
        /// </summary>
        WeakAlt,

        /// <summary>
        /// Strong fill (alternative).
        /// </summary>
        StrongAlt,
    }

    #endregion

    private UnifiedIcon? _leftIcon = null;
    private UnifiedIcon? _rightIcon = null;
    private TextBlock? _label = null;
    private ContentPresenter? _content = null;
    private Border? _border = null;
    private Border? _premiumBadge;
    private UnifiedIcon? _premiumIcon;

    /// <summary>
    /// Defines the Text property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<StandardButton, string?>(nameof(Text), defaultValue: "Standard Button");

    /// <summary>
    /// Defines the LeftIcon property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly StyledProperty<IconValue?> LeftIconProperty = AvaloniaProperty.Register<StandardButton, IconValue?>(nameof(LeftIcon), defaultValue: IconValues.Add);

    /// <summary>
    /// Defines the RightIcon property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly StyledProperty<IconValue?> RightIconProperty = AvaloniaProperty.Register<StandardButton, IconValue?>(nameof(RightIcon), defaultValue: IconValues.PlayArrow);

    /// <summary>
    /// Defines the ShowIcon attached property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly AttachedProperty<ShowIconOptions> ShowIconProperty =
        AvaloniaProperty.RegisterAttached<StandardButton, TemplatedControl, ShowIconOptions>("ShowIcon", defaultValue: ShowIconOptions.None);

    /// <summary>
    /// Defines the Type attached property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly AttachedProperty<Types> TypeProperty = AvaloniaProperty.RegisterAttached<StandardButton, TemplatedControl, Types>("Type", defaultValue: Types.Tertiary);

    /// <summary>
    /// Defines the Size attached property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly AttachedProperty<Sizes> SizeProperty = AvaloniaProperty.RegisterAttached<StandardButton, TemplatedControl, Sizes>("Size", defaultValue: Sizes.Small);

    /// <summary>
    /// Defines the Fill attached property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly AttachedProperty<Fills> FillProperty = AvaloniaProperty.RegisterAttached<StandardButton, TemplatedControl, Fills>("Fill", defaultValue: Fills.Weak);

    /// <summary>
    /// Defines the ShowLabel attached property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly AttachedProperty<bool> ShowLabelProperty = AvaloniaProperty.RegisterAttached<StandardButton, TemplatedControl, bool>("ShowLabel", defaultValue: true);

    /// <summary>
    /// Defines the RequiresPremium attached property of the <see cref="StandardButton"/>.
    /// </summary>
    public static readonly AttachedProperty<bool> RequiresPremiumProperty = AvaloniaProperty.RegisterAttached<StandardButton, TemplatedControl, bool>("RequiresPremium", defaultValue: false);

    /// <summary>
    /// Gets or sets the text of the <see cref="StandardButton"/>.
    /// </summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>
    /// Gets or sets the icon display option of the <see cref="StandardButton"/>.
    /// </summary>
    public ShowIconOptions? ShowIcon
    {
        get => GetValue(ShowIconProperty);
        set => SetValue(ShowIconProperty, value);
    }

    /// <summary>
    /// Gets or sets the left icon of the <see cref="StandardButton"/>.
    /// </summary>
    public IconValue? LeftIcon
    {
        get => GetValue(LeftIconProperty);
        set => SetValue(LeftIconProperty, value);
    }

    /// <summary>
    /// Gets or sets the right icon of the <see cref="StandardButton"/>.
    /// </summary>
    public IconValue? RightIcon
    {
        get => GetValue(RightIconProperty);
        set => SetValue(RightIconProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the label is shown on the <see cref="StandardButton"/>. Defaults to True.
    /// </summary>
    public bool ShowLabel
    {
        get => GetValue(ShowLabelProperty);
        set => SetValue(ShowLabelProperty, value);
    }

    /// <summary>
    /// Gets or sets the type of the <see cref="StandardButton"/>. Defaults to <see cref="Types.Tertiary"/>.
    /// </summary>
    public Types Type
    {
        get => GetValue(TypeProperty);
        set => SetValue(TypeProperty, value);
    }

    /// <summary>
    /// Gets or sets the size of the <see cref="StandardButton"/>. Defaults to <see cref="Sizes.Medium"/>.
    /// </summary>
    public Sizes Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    /// <summary>
    /// Gets or sets the fill option of the <see cref="StandardButton"/>. Defaults to <see cref="Fills.Weak"/>.
    /// </summary>
    public Fills Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the label is shown on the <see cref="StandardButton"/>. Defaults to True.
    /// </summary>
    public bool RequiresPremium
    {
        get => GetValue(RequiresPremiumProperty);
        set => SetValue(RequiresPremiumProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);

        var property = change.Property;
        if (property == LeftIconProperty || property == RightIconProperty || property == TextProperty ||
            property == ShowIconProperty || property == ShowLabelProperty || property == RequiresPremiumProperty ||
            property == ContentProperty)
            UpdateParts();
    }

    /// <inheritdoc/>
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        _content = e.NameScope.Find<ContentPresenter>("PART_ContentPresenter");
        _border = e.NameScope.Find<Border>("PART_Border");
        _label = e.NameScope.Find<TextBlock>("PART_Label");
        _leftIcon = e.NameScope.Find<UnifiedIcon>("PART_LeftIcon");
        _rightIcon = e.NameScope.Find<UnifiedIcon>("PART_RightIcon");
        _premiumBadge = e.NameScope.Find<Border>("PART_PremiumBadge");
        _premiumIcon = e.NameScope.Find<UnifiedIcon>("PART_PremiumIcon");
        UpdateParts();
        base.OnApplyTemplate(e);
    }

    private void UpdateParts()
    {
        if (_content is null || _border is null) return;
        var builtIn = Content is null;
        _content.IsVisible = !builtIn;
        _border.IsVisible = builtIn;
        var mode = builtIn ? ShowIcon : ShowIconOptions.None;
        if (_label is not null)
        {
            _label.Text = Text;
            _label.IsVisible = builtIn && ShowLabel && mode != ShowIconOptions.IconOnly && !string.IsNullOrWhiteSpace(Text);
        }

        SetIcon(_leftIcon, LeftIcon, mode is ShowIconOptions.Left or ShowIconOptions.Both or ShowIconOptions.IconOnly);
        SetIcon(_rightIcon, RightIcon, mode is ShowIconOptions.Right or ShowIconOptions.Both);
        var premium = builtIn && RequiresPremium;
        if (_premiumBadge is not null) _premiumBadge.IsVisible = premium;
        SetIcon(_premiumIcon, IconValues.Premium, premium);
    }

    private static void SetIcon(UnifiedIcon? icon, IconValue? value, bool visible)
    {
        if (icon is null) return;
        // Setting Value constructs the child control, even when the icon is invisible.
        icon.Value = visible ? value : null;
        icon.IsVisible = visible;
    }
}
