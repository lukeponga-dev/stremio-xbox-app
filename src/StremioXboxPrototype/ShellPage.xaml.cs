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
    private string _section = "Home";
    private readonly SolidColorBrush _active = new(Color.FromArgb(255, 33, 71, 89));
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
            FocusContent();
            main.OpenSection(section);
        }
    }

    private void ContentNavigated(object sender, NavigationEventArgs e)
    {
        bool player = e.SourcePageType == typeof(PlayerPage);
        Rail.Visibility = player ? Visibility.Collapsed : Visibility.Visible;
        ContentFrame.Margin = new Thickness(player ? 0 : 76, 0, 0, 0);
        Rail.Width = 76;
    }

    private void RailGotFocus(object sender, RoutedEventArgs e) => Rail.Width = 240;

    private void RailLostFocus(object sender, RoutedEventArgs e)
    {
        if (!Destinations.Children.OfType<Button>().Any(b => b.FocusState != FocusState.Unfocused))
            Rail.Width = 76;
    }

    private void RailKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.GamepadDPadRight or VirtualKey.Right)
        {
            FocusContent();
            e.Handled = true;
        }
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
        if (ContentFrame.Content is MainPage main && main.TryGoBack()) e.Handled = true;
        else if (ContentFrame.Content is PlayerPage player && player.CloseOptions()) e.Handled = true;
        else if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
            e.Handled = true;
        }
        else if (Rail.Width == 76)
        {
            FocusLeftRail();
            e.Handled = true;
        }
    }
}
