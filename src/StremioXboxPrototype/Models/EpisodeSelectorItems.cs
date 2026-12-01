using System.ComponentModel;
using Windows.UI;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace StremioXboxPrototype.Models;

public sealed class SeasonOption : INotifyPropertyChanged
{
    private bool _isSelected;
    public int Number { get; }
    public string Label { get; }
    public Brush PillBackground { get; private set; } = new SolidColorBrush(Color.FromArgb(217, 27, 39, 52));
    public event PropertyChangedEventHandler? PropertyChanged;

    public SeasonOption(int number, string label) { Number = number; Label = label; }

    public void SetSelected(bool selected)
    {
        if (_isSelected == selected) return;
        _isSelected = selected;
        PillBackground = selected
            ? new SolidColorBrush(Color.FromArgb(255, 13, 148, 136))
            : new SolidColorBrush(Color.FromArgb(217, 27, 39, 52));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PillBackground)));
    }
}

public sealed class EpisodeOption
{
    public EpisodeOption(VideoItem video, Uri? fallbackThumbnail, double progress)
    {
        Video = video;
        Progress = progress;
        var thumbnail = Uri.TryCreate(video.Thumbnail, UriKind.Absolute, out var uri)
            ? uri : fallbackThumbnail;
        ThumbnailImage = thumbnail is null ? null : new BitmapImage(thumbnail);
    }

    public double Progress { get; }
    public Windows.UI.Xaml.Visibility ProgressVisibility => Progress > 0 ? Windows.UI.Xaml.Visibility.Visible : Windows.UI.Xaml.Visibility.Collapsed;
    public VideoItem Video { get; }
    public BitmapImage? ThumbnailImage { get; }
    public string EpisodeBadge => Video.EpisodeBadge;
    public string EpisodeRuntimeText => Video.EpisodeRuntimeText;
    public string EpisodeCardTitle => Video.EpisodeCardTitle;
    public string EpisodeOverview => Video.EpisodeOverview;
}
