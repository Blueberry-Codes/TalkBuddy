using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace TalkBuddy.Controls;

/// <summary>
/// The top strip of a Hearth window (one with Classes="hearth"): a small line icon and the
/// window's name on the left, the drag area across the rest, and room on the right for the
/// caption buttons that the window decorations draw on top. Put it in the first row of the
/// window's layout; <see cref="Trailing"/> can hold a control or two (kept clear of the buttons).
/// </summary>
public sealed class HearthTitleBar : Grid
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<HearthTitleBar, string>(nameof(Title), "");
    public static readonly StyledProperty<Geometry?> IconProperty =
        AvaloniaProperty.Register<HearthTitleBar, Geometry?>(nameof(Icon));
    /// <summary>False for windows that show their own big heading: the strip is then just the drag area.</summary>
    public static readonly StyledProperty<bool> ShowTitleProperty =
        AvaloniaProperty.Register<HearthTitleBar, bool>(nameof(ShowTitle), true);
    public static readonly StyledProperty<Control?> TrailingProperty =
        AvaloniaProperty.Register<HearthTitleBar, Control?>(nameof(Trailing));

    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Control? Trailing { get => GetValue(TrailingProperty); set => SetValue(TrailingProperty, value); }
    public bool ShowTitle { get => GetValue(ShowTitleProperty); set => SetValue(ShowTitleProperty, value); }

    private readonly HearthIcon _icon = new() { Size = 15, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new()
    {
        FontSize = 12.5, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly StackPanel _left;
    private readonly ContentControl _trailing = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };

    public HearthTitleBar()
    {
        Height = 48;
        Background = Brushes.Transparent;
        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,150");
        WindowDecorationProperties.SetElementRole(this, WindowDecorationsElementRole.TitleBar);

        _left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Margin = new Thickness(18, 0, 0, 0) };
        _left.Children.Add(_icon);
        _left.Children.Add(_title);
        _title.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextMuted"));
        _icon.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("TextMuted"));
        Children.Add(_left);

        SetColumn(_trailing, 2);
        Children.Add(_trailing);
    }

    private Window? _window;

    // With no Title of its own, the strip shows (and follows) the window's title.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is null) return;
        _window.PropertyChanged += OnWindowPropertyChanged;
        if (string.IsNullOrEmpty(Title)) _title.Text = _window.Title;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null) _window.PropertyChanged -= OnWindowPropertyChanged;
        _window = null;
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.TitleProperty && string.IsNullOrEmpty(Title)) _title.Text = _window?.Title;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty) _title.Text = Title;
        else if (change.Property == IconProperty) { _icon.Data = Icon; _icon.IsVisible = Icon is not null; }
        else if (change.Property == TrailingProperty) _trailing.Content = Trailing;
        else if (change.Property == ShowTitleProperty) _left.IsVisible = ShowTitle;
    }
}
