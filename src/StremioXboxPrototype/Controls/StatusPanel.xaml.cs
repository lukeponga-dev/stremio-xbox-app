using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace StremioXboxPrototype.Controls;

/// <summary>Consistent empty, error and offline message with an optional single action.</summary>
public sealed partial class StatusPanel : UserControl
{
    public StatusPanel() => InitializeComponent();

    public event RoutedEventHandler? ActionClick;

    public string Glyph
    {
        get => IconGlyph.Glyph;
        set => IconGlyph.Glyph = value;
    }

    public string Title
    {
        get => TitleBlock.Text;
        set => TitleBlock.Text = value ?? string.Empty;
    }

    public string Message
    {
        get => MessageBlock.Text;
        set => MessageBlock.Text = value ?? string.Empty;
    }

    public string ActionText
    {
        get => ActionButton.Content as string ?? string.Empty;
        set
        {
            ActionButton.Content = value;
            ActionButton.Visibility = string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public HorizontalAlignment ContentAlignment
    {
        get => Root.HorizontalAlignment;
        set => Root.HorizontalAlignment = value;
    }

    /// <summary>Updates every field at once so callers cannot leave a stale action behind.</summary>
    public void Show(string glyph, string title, string message, string? actionText = null)
    {
        Glyph = glyph;
        Title = title;
        Message = message;
        ActionText = actionText ?? string.Empty;
        Visibility = Visibility.Visible;
    }

    public bool FocusAction() =>
        ActionButton.Visibility == Visibility.Visible && ActionButton.Focus(FocusState.Programmatic);

    private void ActionButtonClick(object sender, RoutedEventArgs e) => ActionClick?.Invoke(this, e);
}
