using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace StremioXboxPrototype;

public sealed partial class ShellPage : Page
{
    private Control? _returnTarget;
    private bool _menuOpen;
    private string _section = "Home";
    private readonly SolidColorBrush _active = new(Color.FromArgb(255, 20, 54, 92));
    private readonly SolidColorBrush _inactive = new(Colors.Transparent);

    public ShellPage()
    {
        InitializeComponent();
        ContentFrame.Tag = this;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SystemNavigationManager.GetForCurrentView().BackRequested += OnBack;
        if (ContentFrame.Content is null) ContentFrame.Navigate(typeof(MainPage));
        SelectSection(_section);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        SystemNavigationManager.GetForCurrentView().BackRequested -= OnBack;

    internal void SelectSection(string section)
    {
        _section = section;
        foreach (var button in Destinations.Children.OfType<Button>())
            button.Background = Equals(button.Tag, section) ? _active : _inactive;
    }

    internal void FocusLeftRail() =>
        Destinations.Children.OfType<Button>().First(b => Equals(b.Tag, _section)).Focus(FocusState.Keyboard);

    internal void FocusContent()
    {
        if (ContentFrame.Content is DependencyObject page &&
            FocusManager.FindFirstFocusableElement(page) is Control first)
            first.Focus(FocusState.Keyboard);
    }

    private void OpenSection(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string section }) return;
        if (ContentFrame.Content is not MainPage && ContentFrame.CanGoBack)
            ContentFrame.GoBack();
        if (ContentFrame.Content is MainPage main)
        {
            _returnTarget = null;
            SetMenuOpen(false);
            main.OpenSection(section);
            if (MenuButtonFocused()) FocusContent();
        }
    }

    private void ContentNavigated(object sender, NavigationEventArgs e)
    {
        bool player = e.SourcePageType == typeof(PlayerPage);
        Rail.Visibility = player ? Visibility.Collapsed : Visibility.Visible;
        ContentFrame.Margin = new Thickness(player ? 0 : 76, 0, 0, 0);
        _returnTarget = null;
        SetMenuOpen(false);
    }

    private bool MenuButtonFocused() =>
        Destinations.Children.OfType<Button>().Any(button => button.FocusState != FocusState.Unfocused);

    private void SetMenuOpen(bool open)
    {
        if (_menuOpen == open) return;
        _menuOpen = open;
        Rail.Width = open ? 264 : 76;
        MenuShade.Visibility = MenuTitle.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in Destinations.Children.OfType<Button>())
            if (button.Content is StackPanel row)
                foreach (var label in row.Children.OfType<TextBlock>())
                    label.Visibility = MenuTitle.Visibility;
    }

    // Moving between rail buttons must never resize the rail or disturb XY focus.
    private void RailGotFocus(object sender, RoutedEventArgs e) => SetMenuOpen(true);

    private void ContentGotFocus(object sender, RoutedEventArgs e)
    {
        SetMenuOpen(false);
        _returnTarget = e.OriginalSource as Control;
    }

    private void DismissMenu(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        ReturnToContent();
    }

    private void ReturnToContent()
    {
        SetMenuOpen(false);
        if (_returnTarget is { IsEnabled: true, Visibility: Visibility.Visible } target &&
            target.Focus(FocusState.Keyboard)) return;
        FocusContent();
    }

    private void RailKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.GamepadDPadRight:
            case VirtualKey.GamepadLeftThumbstickRight:
            case VirtualKey.Right:
            case VirtualKey.GamepadB:
            case VirtualKey.GamepadX:
            case VirtualKey.Escape:
                e.Handled = true;
                ReturnToContent();
                break;
            case VirtualKey.GamepadDPadUp:
            case VirtualKey.GamepadLeftThumbstickUp:
            case VirtualKey.Up:
            case VirtualKey.GamepadDPadDown:
            case VirtualKey.GamepadLeftThumbstickDown:
            case VirtualKey.Down:
                e.Handled = true;
                var buttons = Destinations.Children.OfType<Button>().ToList();
                var index = buttons.FindIndex(button => button.FocusState != FocusState.Unfocused);
                var up = e.Key is VirtualKey.GamepadDPadUp or VirtualKey.GamepadLeftThumbstickUp or VirtualKey.Up;
                var next = index + (up ? -1 : 1);
                if (index >= 0 && next >= 0 && next < buttons.Count)
                    buttons[next].Focus(FocusState.Keyboard);
                break;
        }
    }

    // LB / RB switch top-level tabs from anywhere on the main screen (rail or content).
    // Details and Player handle the shoulder buttons themselves, so only MainPage is affected.
    private void ShellKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key is not (VirtualKey.GamepadLeftShoulder or VirtualKey.GamepadRightShoulder)) return;
        if (ContentFrame.Content is not MainPage main) return;
        if (FocusManager.GetFocusedElement() is TextBox or PasswordBox) return;

        e.Handled = true;
        var railFocused = MenuButtonFocused();
        main.CycleSection(e.Key == VirtualKey.GamepadRightShoulder ? 1 : -1);
        if (railFocused) FocusLeftRail();
        else if (FocusManager.GetFocusedElement() is null) FocusContent();
    }

    private void ContentFocusBoundary(UIElement sender, NoFocusCandidateFoundEventArgs args)
    {
        if (args.Direction == FocusNavigationDirection.Left && Rail.Visibility == Visibility.Visible)
        {
            FocusLeftRail();
            args.Handled = true;
        }
    }

    private void OnBack(object? sender, BackRequestedEventArgs e)
    {
        if (e.Handled) return;
        if (_menuOpen)
        {
            e.Handled = true;
            ReturnToContent();
            return;
        }
        if (ContentFrame.Content is MainPage main && main.TryGoBack()) e.Handled = true;
        else if (ContentFrame.Content is PlayerPage player && player.CloseOptions()) e.Handled = true;
        else if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
            e.Handled = true;
        }
        else if (Rail.Visibility == Visibility.Visible)
        {
            FocusLeftRail();
            e.Handled = true;
        }
    }
}
