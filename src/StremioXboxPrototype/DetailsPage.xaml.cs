using System.Collections.ObjectModel;
using StremioXboxPrototype.Models;
using StremioXboxPrototype.Services;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace StremioXboxPrototype;

/// <summary>Controller-first details, episode selection and add-on stream discovery.</summary>
public sealed partial class DetailsPage : Page
{
    private enum EmptyStateAction { None, OpenAddons, Retry }

    // A successful server check is reused briefly so consecutive plays do not re-probe.
    private static readonly TimeSpan ServerCheckReuse = TimeSpan.FromMinutes(2);
    private static DateTimeOffset _serverHealthyUntil;

    // Recently found sources per title/episode and add-on set. Short-lived because
    // add-on results (seeders, expiring direct links) go stale quickly. UI thread only.
    private static readonly BoundedCache<string, List<StreamItem>> SourceCache = new(40, TimeSpan.FromMinutes(5));

    private static string SourceCacheKey(string type, string videoId, IEnumerable<AddonEndpoint> addons) =>
        type + "|" + videoId + "|" + string.Join(",", addons.Select(addon => addon.ManifestUri.AbsoluteUri).OrderBy(uri => uri, StringComparer.Ordinal));

    private readonly StremioAddonClient _client = new();
    private readonly StremioAccountClient _accountClient = new();
    private readonly StremioStreamingServiceClient _serviceClient = new();
    private Task<bool>? _loadTask;
    private bool _waitingToPlay;
    private StreamItem? _pendingServerStream;
    private Storyboard? _skeletonPulse;
    private EmptyStateAction _emptyAction;
    private MetaItem? _item;
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _metadataRequest;
    private bool _isOpeningStream;
    private StreamItem? _returnSource;
    private bool _restoreSourceFocus;
    private string? _resultsVideoId;
    private bool _isUpdatingSelectors;
    private WatchProgress? _resume;
    private List<VideoItem> _seriesVideos = new();
    private VideoItem? _selectedVideo;

    public DetailsPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        Loaded += DetailsPageLoaded;
    }

    private void DetailsPageLoaded(object sender, RoutedEventArgs e)
    {
        if (_restoreSourceFocus && _returnSource is not null)
        {
            _restoreSourceFocus = false;
            StreamList.SelectedItem = _returnSource;
            StreamList.ScrollIntoView(_returnSource);
            StreamList.UpdateLayout();
            if (StreamList.ContainerFromItem(_returnSource) is Control source && source.Focus(FocusState.Keyboard)) return;
            if (StreamList.Focus(FocusState.Keyboard)) return;
        }
        LoadStreamsButton.Focus(FocusState.Programmatic);
    }

    private void DetailsPageKeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.GamepadB || e.Key == VirtualKey.Escape)
        {
            GoBack();
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.GamepadLeftShoulder)
        {
            MoveSeason(-1);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.GamepadRightShoulder)
        {
            MoveSeason(1);
            e.Handled = true;
        }
    }

    private void ShelfFocusChanged(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not ListViewItem card) return;
        card.CenterPoint = new System.Numerics.Vector3((float)card.ActualWidth / 2, (float)card.ActualHeight / 2, 0);
        card.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(80) };
        card.Scale = card.FocusState == FocusState.Unfocused
            ? System.Numerics.Vector3.One : new System.Numerics.Vector3(1.04f, 1.04f, 1);
    }

    private void MoveSeason(int delta)
    {
        if (SeasonRail.Items.Count == 0) return;
        var current = Math.Max(0, SeasonRail.SelectedIndex);
        var next = (current + delta + SeasonRail.Items.Count) % SeasonRail.Items.Count;
        if (next == current) return;
        SeasonRail.SelectedIndex = next;
        if (SeasonRail.ContainerFromIndex(next) is Control container)
            container.StartBringIntoView();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ResetStreamOpening();
        if (e.NavigationMode == NavigationMode.Back && _returnSource is not null &&
            e.Parameter is MetaItem previous && _item is not null && previous.Id == _item.Id && previous.Type == _item.Type)
        {
            _restoreSourceFocus = true;
            BusyIndicator.IsActive = false;
            StreamStatusText.Text = DescribeStreams(StreamList.Items.OfType<StreamItem>().ToList(), false);
            return;
        }
        _returnSource = null;
        _restoreSourceFocus = false;
        _resultsVideoId = null;
        _waitingToPlay = false;
        _pendingServerStream = null;
        ServerOfflineBanner.Visibility = Visibility.Collapsed;
        HideStreamsEmpty();
        SetSkeletonVisible(false);

        _metadataRequest?.Cancel();
        _request?.Cancel();

        var metadataRequest = new CancellationTokenSource();
        _metadataRequest = metadataRequest;

        StreamList.ItemsSource = null;
        SeasonRail.ItemsSource = null;
        EpisodeRail.ItemsSource = null;
        _seriesVideos.Clear();
        _selectedVideo = null;

        _item = e.Parameter as MetaItem;
        if (_item is null)
        {
            metadataRequest.Dispose();
            _metadataRequest = null;
            return;
        }

        _resume = PrototypeSettings.GetWatchHistory().FirstOrDefault(progress =>
            progress.Item.Type == _item.Type && progress.Item.Id == _item.Id) ?? _item.WatchProgress;
        ApplyItem(_item);
        UpdateLibraryButton();

        // Movies need no metadata to search for sources (the video ID is the title ID),
        // so start the source search now instead of after the metadata round trip.
        var isMovie = !string.Equals(_item.Type, "series", StringComparison.OrdinalIgnoreCase);
        Task<bool>? earlyStreams = isMovie ? LoadStreamsAsync() : null;

        try
        {
            try
            {
                var complete = await _client.GetMetaAsync(_item.Type, _item.Id, metadataRequest.Token);
                metadataRequest.Token.ThrowIfCancellationRequested();
                // Re-applying a movie only refreshes text and artwork, so it is safe while sources load.
                if (complete is not null && complete.Id == _item.Id && complete.Type == _item.Type &&
                    (isMovie || (_request is null && _resultsVideoId is null)))
                {
                    _item = complete;
                    ApplyItem(complete);
                }
            }
            catch (OperationCanceledException) when (metadataRequest.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                DiagnosticsService.Current.Warn("details", "Metadata enrichment failed: " + exception.Message);
            }

            metadataRequest.Token.ThrowIfCancellationRequested();
            if (!string.Equals(_item.Type, "series", StringComparison.OrdinalIgnoreCase) &&
                _request is null && _resultsVideoId is null) await LoadStreamsAsync();
        }
        catch (OperationCanceledException) when (metadataRequest.IsCancellationRequested)
        {
            // Navigation away cancels metadata and stream work.
        }
        finally
        {
            if (ReferenceEquals(_metadataRequest, metadataRequest))
                _metadataRequest = null;
            metadataRequest.Dispose();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _metadataRequest?.Cancel();
        _request?.Cancel();
        base.OnNavigatedFrom(e);
    }

    private void ApplyItem(MetaItem item)
    {
        TitleText.Text = item.Name;
        var rating = string.IsNullOrWhiteSpace(item.ImdbRating) ? "Not rated" : "★ " + item.ImdbRating;
        var year = string.IsNullOrWhiteSpace(item.ReleaseInfo) ? "Year unknown" : item.ReleaseInfo;
        var runtime = string.IsNullOrWhiteSpace(item.Runtime) ? "Runtime unavailable" : item.Runtime;
        SubtitleText.Text = string.Join("  •  ", new[] { year, rating, runtime });
        var synopsis = string.IsNullOrWhiteSpace(item.Description)
            ? "No synopsis supplied by the metadata provider."
            : item.Description;
        DescriptionText.Text = synopsis;
        AboutDescriptionText.Text = synopsis;

        var genreText = item.Genres is { Count: > 0 } ? string.Join(", ", item.Genres) : "Not supplied";
        var castText = item.Cast is { Count: > 0 } ? string.Join(", ", item.Cast) : "Not supplied";
        AboutMetadataText.Text = string.Join(Environment.NewLine, new[]
        {
            "Release year: " + year,
            "Rating: " + rating,
            "Runtime: " + runtime,
            "Genres: " + genreText,
            "Cast: " + castText,
            "IMDb ID: " + item.Id
        });

        // Skip reloading identical artwork when fuller metadata arrives for the same title.
        if (Uri.TryCreate(item.Background, UriKind.Absolute, out var backdropUri) &&
            (Backdrop.Source as BitmapImage)?.UriSource?.AbsoluteUri != backdropUri.AbsoluteUri)
            Backdrop.Source = new BitmapImage(backdropUri) { DecodePixelWidth = 1920 };

        var isSeries = string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase);
        _seriesVideos = isSeries
            ? item.Videos
                .Where(video => EpisodeIdentity.Resolve(item.Id, video) is not null)
                .OrderBy(video => GetSeasonNumber(video))
                .ThenBy(GetEpisodeNumber)
                .ToList()
            : new List<VideoItem>();

        _isUpdatingSelectors = true;
        try
        {
            var seasons = _seriesVideos
                .Select(GetSeasonNumber)
                .Distinct()
                .OrderBy(number => number == 0 ? int.MaxValue : number)
                .Select(number => new SeasonOption(number, number == 0 ? "Specials" : $"Season {number}"))
                .ToList();

            SeriesSelectionPanel.Visibility = seasons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            EpisodeRailPanel.Visibility = seasons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SeasonRail.ItemsSource = seasons;

            VideoItem? resumeVideo = _seriesVideos.FirstOrDefault(video =>
                string.Equals(video.Id, _resume?.VideoId, StringComparison.Ordinal));
            var savedId = PrototypeSettings.GetSelectedEpisode(item.Id);
            var defaultVideo = _seriesVideos.FirstOrDefault(video => video.Id == savedId) ?? resumeVideo
                ?? _seriesVideos.FirstOrDefault(video => GetSeasonNumber(video) == 1 && GetEpisodeNumber(video) == 1)
                ?? _seriesVideos.FirstOrDefault(video => GetSeasonNumber(video) > 0)
                ?? _seriesVideos.FirstOrDefault();

            if (defaultVideo is not null)
            {
                var seasonNumber = GetSeasonNumber(defaultVideo);
                SeasonRail.SelectedItem = seasons.FirstOrDefault(season => season.Number == seasonNumber);
                SetActiveSeason(seasonNumber);
                PopulateEpisodes(seasonNumber, defaultVideo);
            }
            else
            {
                EpisodeRail.ItemsSource = null;
                _selectedVideo = null;
            }
        }
        finally
        {
            _isUpdatingSelectors = false;
        }

        UpdateHeroPlayLabel();
        if (isSeries) ResetEpisodeSources();
        ConfigureControllerFocus();
    }

    private void SetActiveSeason(int seasonNumber)
    {
        foreach (var season in SeasonRail.Items.OfType<SeasonOption>())
            season.SetSelected(season.Number == seasonNumber);
    }

    private void PopulateEpisodes(int seasonNumber, VideoItem? preferred = null)
    {
        var episodes = _seriesVideos
            .Where(video => GetSeasonNumber(video) == seasonNumber)
            .OrderBy(GetEpisodeNumber)
            .ToList();

        var fallbackThumbnail = Uri.TryCreate(_item?.Background, UriKind.Absolute, out var uri) ? uri : null;
        var options = episodes.Select(video => new EpisodeOption(video, fallbackThumbnail,
            _resume?.VideoId == video.Id ? _resume.Percent : 0)).ToList();
        EpisodeRail.ItemsSource = options;
        var selected = preferred is not null && episodes.Any(video => video.Id == preferred.Id)
            ? episodes.First(video => video.Id == preferred.Id)
            : episodes.FirstOrDefault(video => video.Id == _resume?.VideoId)
              ?? episodes.FirstOrDefault(video => GetEpisodeNumber(video) == 1)
              ?? episodes.FirstOrDefault();

        EpisodeRail.SelectedItem = options.FirstOrDefault(option => option.Video == selected);
        _selectedVideo = selected;
        UpdateHeroPlayLabel();
        ConfigureControllerFocus();
    }

    private int GetSeasonNumber(VideoItem video)
    {
        if (video.Season.HasValue)
            return video.Season.Value;

        if (_item is not null && EpisodeIdentity.TryParse(_item.Id, video.Id, out var season, out _))
            return season;

        return 1;
    }

    private int GetEpisodeNumber(VideoItem video)
    {
        if (video.Episode.HasValue)
            return video.Episode.Value;

        if (_item is not null && EpisodeIdentity.TryParse(_item.Id, video.Id, out _, out var episode))
            return episode;

        return int.MaxValue;
    }

    private void UpdateHeroPlayLabel()
    {
        if (_item is null) return;
        if (!string.Equals(_item.Type, "series", StringComparison.OrdinalIgnoreCase))
        {
            SelectedEpisodeText.Text = string.Empty;
            SelectedEpisodeText.Visibility = Visibility.Collapsed;
            LoadStreamsButton.Content = "Play" + RecommendedSuffix();
            return;
        }

        if (_selectedVideo is VideoItem selectedVideo &&
            (EpisodeIdentity.TryParse(_item.Id, selectedVideo.Id, out _, out _) ||
             GetEpisodeNumber(selectedVideo) != int.MaxValue))
        {
            var season = GetSeasonNumber(selectedVideo);
            var episode = GetEpisodeNumber(selectedVideo);
            var seasonText = season == 0 ? "Specials" : $"Season {season}";
            var episodeTitle = selectedVideo.DisplayEpisodeTitle;

            SelectedEpisodeText.Text = $"{seasonText}  •  Episode {episode}: {episodeTitle}";
            SelectedEpisodeText.Visibility = Visibility.Visible;
            LoadStreamsButton.Content = $"Play S{season} E{episode}" + RecommendedSuffix();
        }
        else
        {
            SelectedEpisodeText.Text = "Select a season and episode";
            SelectedEpisodeText.Visibility = Visibility.Visible;
            LoadStreamsButton.Content = "Choose an episode";
        }
    }

    private void ConfigureControllerFocus()
    {
        LoadStreamsButton.XYFocusRight = LibraryButton;
        LibraryButton.XYFocusLeft = LoadStreamsButton;

        var hasSeries = SeriesSelectionPanel.Visibility == Visibility.Visible;
        var hasEpisodes = EpisodeRail.Items.Count > 0;
        Control firstContent = hasSeries ? (Control)SeasonRail : StreamList;
        LoadStreamsButton.XYFocusDown = firstContent;
        LibraryButton.XYFocusDown = firstContent;

        SeasonRail.XYFocusDown = hasEpisodes ? EpisodeRail : StreamList;
        SeasonRail.XYFocusUp = LoadStreamsButton;
        EpisodeRail.XYFocusUp = SeasonRail;
        EpisodeRail.XYFocusDown = StreamList;
        StreamList.XYFocusUp = hasEpisodes ? EpisodeRail : hasSeries ? SeasonRail : LoadStreamsButton;
        BackButton.XYFocusDown = LoadStreamsButton;
    }

    private void GoBack(object sender, RoutedEventArgs e) => GoBack();

    private void GoBack()
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }

    private void SeasonItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SeasonOption season)
            SeasonRail.SelectedItem = season;
    }

    private void SeasonSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSelectors || _item is null ||
            SeasonRail.SelectedItem is not SeasonOption season)
            return;

        _isUpdatingSelectors = true;
        try
        {
            PopulateEpisodes(season.Number);
            SetActiveSeason(season.Number);
        }
        finally
        {
            _isUpdatingSelectors = false;
        }

        if (_selectedVideo is not null) PrototypeSettings.SaveSelectedEpisode(_item.Id, _selectedVideo.Id);
        ResetEpisodeSources();
    }

    private async void EpisodeItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not EpisodeOption option) return;
        EpisodeRail.SelectedItem = option;
        if (_request is null && StreamList.Items.Count == 0)
            await LoadStreamsAsync();
    }

    private void EpisodeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSelectors || EpisodeRail.SelectedItem is not EpisodeOption option)
            return;
        var video = option.Video;
        if (string.Equals(_selectedVideo?.Id, video.Id, StringComparison.Ordinal))
            return;

        _selectedVideo = video;
        if (_item is not null) PrototypeSettings.SaveSelectedEpisode(_item.Id, video.Id);
        UpdateHeroPlayLabel();
        ResetEpisodeSources();
    }

    private void ResetEpisodeSources()
    {
        _request?.Cancel();
        _request = null;
        _resultsVideoId = null;
        StreamList.ItemsSource = null;
        BusyIndicator.IsActive = false;
        LoadStreamsButton.IsEnabled = GetSelectedVideoId() is not null;
        StreamsHeading.Text = _selectedVideo is null ? "Streams" : $"Streams for {_selectedVideo.EpisodeBadge}";
        StreamStatusText.Text = LoadStreamsButton.IsEnabled
            ? "Select the episode to see sources, or choose Play."
            : "No verified episode is available.";
        _waitingToPlay = false;
        _pendingServerStream = null;
        ServerOfflineBanner.Visibility = Visibility.Collapsed;
        HideStreamsEmpty();
        SetSkeletonVisible(false);
        UpdateHeroPlayLabel();
    }

    private string? GetSelectedVideoId()
    {
        if (_item is null) return null;
        if (!string.Equals(_item.Type, "series", StringComparison.OrdinalIgnoreCase))
            return _item.Id;

        return EpisodeIdentity.Resolve(_item.Id, (EpisodeRail.SelectedItem as EpisodeOption)?.Video);
    }

    // One press: play the recommended (first-ranked) source. If sources are still
    // loading, wait for every add-on so the best one is chosen, then play it.
    private async void PlayFirstStream(object sender, RoutedEventArgs e)
    {
        if (_waitingToPlay) return;
        var requestedId = GetSelectedVideoId();
        bool loaded;
        if (_request is not null && _loadTask is { } pending)
        {
            _waitingToPlay = true;
            StreamStatusText.Text = "Finding the best source\u2026";
            try { loaded = await pending; }
            finally { _waitingToPlay = false; }
        }
        else if (StreamList.Items.Count > 0)
        {
            loaded = true;
        }
        else
        {
            loaded = await LoadStreamsAsync();
        }

        if (!loaded || !ReferenceEquals(Frame?.Content, this) || requestedId != _resultsVideoId) return;
        if (StreamList.Items.Count > 0 && StreamList.Items[0] is StreamItem best)
            await PlaySelectedStreamAsync(best);
    }

    private string RecommendedSuffix()
    {
        var best = StreamList.Items.OfType<StreamItem>().FirstOrDefault();
        var label = best is null ? null : StreamQuality.Label(StreamQuality.Rank(best));
        return label is null ? string.Empty : "  \u00B7  " + label;
    }

    private static void InsertRanked(ObservableCollection<StreamItem> streams, StreamItem stream)
    {
        // Later add-ons can return better sources, so keep the whole list ranked, not just each batch.
        var index = 0;
        while (index < streams.Count && StreamPlaybackOrder.Compare(streams[index], stream) <= 0) index++;
        streams.Insert(index, stream);
    }

    private void MarkRecommended(IList<StreamItem> streams)
    {
        for (var i = 0; i < streams.Count; i++) streams[i].IsRecommended = i == 0;
        UpdateHeroPlayLabel();
    }

    private void SetSkeletonVisible(bool visible)
    {
        StreamSkeleton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            _skeletonPulse?.Stop();
            return;
        }
        if (_skeletonPulse is null)
        {
            var pulse = new DoubleAnimation
            {
                From = 1, To = 0.45, Duration = new Duration(TimeSpan.FromMilliseconds(700)),
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Storyboard.SetTarget(pulse, StreamSkeleton);
            Storyboard.SetTargetProperty(pulse, "Opacity");
            _skeletonPulse = new Storyboard();
            _skeletonPulse.Children.Add(pulse);
        }
        _skeletonPulse.Begin();
    }

    private void ShowStreamsEmpty(string glyph, string title, string message, string? actionText, EmptyStateAction action)
    {
        _emptyAction = action;
        StreamsEmptyState.Show(glyph, title, message, actionText);
    }

    private void HideStreamsEmpty()
    {
        _emptyAction = EmptyStateAction.None;
        StreamsEmptyState.Visibility = Visibility.Collapsed;
    }

    private async void StreamsEmptyAction(object sender, RoutedEventArgs e)
    {
        switch (_emptyAction)
        {
            case EmptyStateAction.Retry:
                await LoadStreamsAsync();
                break;
            case EmptyStateAction.OpenAddons:
                if (Frame.CanGoBack) Frame.GoBack();
                if (Frame.Content is MainPage main) main.OpenSection("Add-ons");
                break;
        }
    }

    private async Task<bool> IsServerReachableAsync(Uri serviceUrl)
    {
        if (DateTimeOffset.UtcNow < _serverHealthyUntil) return true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            await _serviceClient.TestAsync(serviceUrl, timeout.Token);
            _serverHealthyUntil = DateTimeOffset.UtcNow + ServerCheckReuse;
            return true;
        }
        catch (Exception exception)
        {
            _serverHealthyUntil = default;
            DiagnosticsService.Current.Warn("server", $"Streaming server {serviceUrl.Host} unreachable: {exception.Message}");
            return false;
        }
    }

    private void ShowServerOffline(Uri serviceUrl, bool retried = false)
    {
        var hasDirect = StreamList.Items.OfType<StreamItem>()
            .Any(stream => stream.Resolution.Kind == StreamResolutionKind.NativeDirect);
        ServerOfflineText.Text = (retried ? "Still can't reach " : "Can't reach ") + serviceUrl.Host +
            ". Check that your server is running, then retry." +
            (hasDirect ? " Direct sources can still play." : string.Empty);
        ServerOfflineBanner.Visibility = Visibility.Visible;
        StreamStatusText.Text = "Server offline";
        ServerRetryButton.Focus(FocusState.Keyboard);
    }

    private async void RetryServer(object sender, RoutedEventArgs e)
    {
        var serviceUrl = PrototypeSettings.GetStreamingServiceUrl();
        if (serviceUrl is null) return;
        ServerRetryButton.IsEnabled = false;
        ServerRetryButton.Content = "Checking\u2026";
        try
        {
            if (!await IsServerReachableAsync(serviceUrl))
            {
                ShowServerOffline(serviceUrl, retried: true);
                return;
            }
            ServerOfflineBanner.Visibility = Visibility.Collapsed;
            StreamStatusText.Text = DescribeStreams(StreamList.Items.OfType<StreamItem>().ToList(), false);
            var pending = _pendingServerStream;
            _pendingServerStream = null;
            if (pending is not null && StreamList.Items.Contains(pending))
                await PlaySelectedStreamAsync(pending);
            else
                LoadStreamsButton.Focus(FocusState.Keyboard);
        }
        finally
        {
            ServerRetryButton.IsEnabled = true;
            ServerRetryButton.Content = "Retry";
        }
    }

    private async void ToggleLibrary(object sender, RoutedEventArgs e)
    {
        if (_item is null) return;
        var accountId = PrototypeSettings.ActiveAccountId;
        try
        {
            var added = PrototypeSettings.ToggleLibrary(_item);
            DiagnosticsService.Current.Info("library", $"{(added ? "Added" : "Removed")} {_item.Id}");
            UpdateLibraryButton();
        }
        catch (Exception exception)
        {
            DiagnosticsService.Current.Warn("library", "Could not save library change: " + exception.Message);
            return;
        }

        if (accountId is null) return;
        try
        {
            var session = _accountClient.TryGetSession();
            if (session is not null)
            {
                var user = await _accountClient.GetUserAsync(session.AuthKey);
                if (string.Equals(user.Id, accountId, StringComparison.Ordinal))
                    await AccountLibrarySync.SyncAsync(_accountClient, accountId, session.AuthKey);
            }
        }
        catch (Exception exception)
        {
            DiagnosticsService.Current.Warn("library", "Library change will retry on the next account sync: " + exception.Message);
        }
    }
    private void UpdateLibraryButton()
    {
        if (_item is null) return;
        try
        {
            LibraryButton.Content = PrototypeSettings.IsInLibrary(_item.Id)
                ? "Remove from Library" : "Add to Library";
        }
        catch (Exception exception) when (PrototypeSettings.IsAccountStorageException(exception))
        {
            DiagnosticsService.Current.Warn("library", $"Could not read saved library ({exception.GetType().Name}).");
            LibraryButton.Content = "Add to Library";
        }
    }

    private Task<bool> LoadStreamsAsync()
    {
        var task = LoadStreamsCoreAsync();
        _loadTask = task;
        return task;
    }

    private async Task<bool> LoadStreamsCoreAsync()
    {
        if (_item is null) return false;

        var videoId = GetSelectedVideoId();
        _resultsVideoId = null;
        HideStreamsEmpty();
        ServerOfflineBanner.Visibility = Visibility.Collapsed;
        StreamsHeading.Text = _selectedVideo is null ? "Streams" : $"Streams for {_selectedVideo.EpisodeBadge}";
        if (string.IsNullOrWhiteSpace(videoId))
        {
            _request?.Cancel();
            StreamList.ItemsSource = null;
            BusyIndicator.IsActive = false;
            LoadStreamsButton.IsEnabled = true;
            StreamStatusText.Text = string.Equals(_item.Type, "series", StringComparison.OrdinalIgnoreCase)
                ? "No verified episode is selected. Add-ons have not been queried."
                : "No playable item is selected.";
            return false;
        }

        DiagnosticsService.Current.Info("streams", $"Loading {_item.Type} streams for exact video ID {videoId}");
        _request?.Cancel();
        StreamList.ItemsSource = null;

        // A storage failure is not the same as having no installed providers.
        if (!PrototypeSettings.TryGetStreamAddons(out var addons))
        {
            BusyIndicator.IsActive = false;
            LoadStreamsButton.IsEnabled = true;
            SetSkeletonVisible(false);
            StreamStatusText.Text = "Saved stream providers could not be read.";
            ShowStreamsEmpty("\uEA86", "Stream providers unavailable",
                "Check local storage and try again, or open Add-ons.", "Open Add-ons", EmptyStateAction.OpenAddons);
            return false;
        }

        if (addons.Count == 0)
        {
            BusyIndicator.IsActive = false;
            LoadStreamsButton.IsEnabled = true;
            StreamStatusText.Text = "No stream providers";
            ShowStreamsEmpty("\uEA86", "No stream providers yet",
                "Add a provider in Add-ons, or sign in to sync your Stremio add-ons.", "Open Add-ons",
                EmptyStateAction.OpenAddons);
            return false;
        }

        // Revisiting a title within a few minutes reuses its ranked sources instantly.
        var cacheKey = SourceCacheKey(_item.Type, videoId, addons);
        if (SourceCache.TryGetValue(cacheKey, out var cachedSources))
        {
            var restored = new ObservableCollection<StreamItem>(cachedSources);
            StreamList.ItemsSource = restored;
            _resultsVideoId = videoId;
            BusyIndicator.IsActive = false;
            LoadStreamsButton.IsEnabled = true;
            MarkRecommended(restored);
            StreamStatusText.Text = DescribeStreams(restored, checkingProviders: false) + "  \u2022  Recently found";
            return true;
        }

        var request = new CancellationTokenSource();
        _request = request;
        var cancellationToken = request.Token;
        BusyIndicator.IsActive = true;
        // Play stays enabled: pressing it while loading waits for the best source.
        LoadStreamsButton.IsEnabled = true;
        SetSkeletonVisible(true);
        StreamStatusText.Text = $"Searching {addons.Count} add-on(s)\u2026";

        var type = _item.Type;
        var remaining = addons.Count;
        var timedOut = 0;
        var failed = 0;
        var streams = new ObservableCollection<StreamItem>();
        var identities = new HashSet<string>(StringComparer.Ordinal);
        StreamList.ItemsSource = streams;

        try
        {
            await foreach (var result in StreamQueries.FetchAsync(addons, videoId,
                (addon, id, token) => _client.GetStreamsAsync(addon, type, id, token),
                TimeSpan.FromSeconds(12), cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                remaining--;
                if (result.Status == ProviderStatus.TimedOut) timedOut++;
                if (result.Status == ProviderStatus.Failed) failed++;
                // Insert each source at its global rank; inserting (not replacing) keeps focused containers alive.
                foreach (var stream in OrderAndDeduplicateStreams(result.Streams.Where(IsPlayable)))
                    if (identities.Add(StreamIdentity(stream))) InsertRanked(streams, stream);
                _resultsVideoId = result.VideoId;
                if (streams.Count > 0) SetSkeletonVisible(false);
                MarkRecommended(streams);
                if (!_waitingToPlay) StreamStatusText.Text = DescribeStreams(streams, remaining > 0);
            }

            cancellationToken.ThrowIfCancellationRequested();
            SetSkeletonVisible(false);
            var playable = streams;
            var label = _selectedVideo is null ? "this title" : _selectedVideo.EpisodeBadge;
            if (playable.Count == 0 && failed + timedOut == addons.Count)
            {
                StreamStatusText.Text = "No providers responded";
                ShowStreamsEmpty("\uE783", "Your add-ons didn't respond",
                    $"None of your {addons.Count} add-on(s) answered in time. Check your connection, then try again.",
                    "Try again", EmptyStateAction.Retry);
                return true;
            }
            if (playable.Count == 0)
            {
                StreamStatusText.Text = "No playable sources";
                ShowStreamsEmpty("\uE721", "No playable sources found",
                    $"Your add-ons had nothing this console can play for {label}. Try another episode, or add more providers.",
                    "Open Add-ons", EmptyStateAction.OpenAddons);
                return true;
            }

            StreamStatusText.Text = DescribeStreams(playable, checkingProviders: false) +
                (PrototypeSettings.GetWatchProgress(_item.Type, _item.Id, videoId) is WatchProgress progress
                    ? $"  \u2022  Resume available: {progress.RemainingText}"
                    : "");
            if (timedOut > 0) StreamStatusText.Text += $"  Timed out: {timedOut}.";
            if (failed > 0) StreamStatusText.Text += $"  Failed: {failed}.";
            // Don't cache partial results: a slow provider deserves another chance next time.
            if (timedOut == 0 && failed == 0) SourceCache.Set(cacheKey, playable.ToList());
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                BusyIndicator.IsActive = false;
                SetSkeletonVisible(false);
                LoadStreamsButton.IsEnabled = true;
                _request = null;
            }
            request.Dispose();
        }
    }

    private static bool IsPlayable(StreamItem stream) =>
        stream.Resolution.Kind is StreamResolutionKind.NativeDirect or StreamResolutionKind.RequiresStreamingService;

    private static string DescribeStreams(IReadOnlyCollection<StreamItem> streams, bool checkingProviders)
    {
        var direct = streams.Count(stream => stream.Resolution.Kind == StreamResolutionKind.NativeDirect);
        var service = streams.Count(stream => stream.Resolution.Kind == StreamResolutionKind.RequiresStreamingService);
        var parts = new List<string>();
        if (direct > 0) parts.Add($"{direct} direct");
        if (service > 0) parts.Add($"{service} server-backed");
        if (parts.Count == 0)
            return checkingProviders ? "Checking add-ons…" : "No playable streams found.";

        var status = string.Join(" + ", parts) + " stream(s) found";
        if (service > 0 && PrototypeSettings.GetStreamingServiceUrl() is null)
            status += ". Connect a compatible streaming service to play server-backed sources.";
        if (checkingProviders) status += "  •  Checking more add-ons…";
        return status;
    }

    private static List<StreamItem> OrderAndDeduplicateStreams(IEnumerable<StreamItem> streams) =>
        StreamPlaybackOrder.Order(streams)
            .GroupBy(StreamIdentity, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();

    private static string StreamIdentity(StreamItem stream)
    {
        if (stream.Resolution.PlaybackUri is not null)
            return stream.Resolution.PlaybackUri.AbsoluteUri;
        if (!string.IsNullOrWhiteSpace(stream.InfoHash))
            return $"torrent:{stream.InfoHash}:{stream.FileIndex}";
        if (!string.IsNullOrWhiteSpace(stream.Url)) return stream.Url;
        return $"{stream.Provider}:{stream.Name}:{stream.Title}:{stream.Description}";
    }

    private void StreamContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemIndex != 0) return;
        args.ItemContainer.XYFocusUp = EpisodeRail.Items.Count > 0
            ? EpisodeRail
            : LoadStreamsButton;
    }

    private async void PlayStream(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is StreamItem stream)
            await PlaySelectedStreamAsync(stream);
    }

    private async Task PlaySelectedStreamAsync(StreamItem stream)
    {
        if (_item is null || _isOpeningStream) return;
        var selectedVideoId = GetSelectedVideoId();
        if (string.IsNullOrWhiteSpace(selectedVideoId) || selectedVideoId != _resultsVideoId || !StreamList.Items.Contains(stream))
        {
            StreamStatusText.Text = "Choose a valid episode before playing a series stream.";
            return;
        }

        DiagnosticsService.Current.Info("streams",
            $"Selected {stream.Provider} source for exact video ID {selectedVideoId}");
        _returnSource = stream;
        _isOpeningStream = true;
        StreamList.IsEnabled = false;
        LoadStreamsButton.IsEnabled = false;
        StreamStatusText.Text = stream.Resolution.Kind == StreamResolutionKind.NativeDirect
            ? "Opening stream…"
            : "Preparing stream through Stremio Service…";

        if (stream.Resolution.Kind == StreamResolutionKind.NativeDirect &&
            stream.Resolution.PlaybackUri is not null)
        {
            OpenPlayer(new PlaybackRequest(stream.Resolution.PlaybackUri, _item.Name,
                stream.Provider, _item, selectedVideoId));
            return;
        }

        if (stream.Resolution.Kind == StreamResolutionKind.RequiresStreamingService)
        {
            var serviceUrl = PrototypeSettings.GetStreamingServiceUrl();
            if (serviceUrl is null)
            {
                await new ContentDialog
                {
                    Title = "Connect your playback server",
                    Content = "Open Server under Developer / Advanced, connect your server, then try this stream again.",
                    CloseButtonText = "OK"
                }.ShowAsync();
                ResetStreamOpening();
                return;
            }

            // Check the server first so an outage shows a clear notice here,
            // rather than a generic playback error after the player opens.
            StreamStatusText.Text = "Checking your streaming server\u2026";
            if (!await IsServerReachableAsync(serviceUrl))
            {
                _pendingServerStream = stream;
                ResetStreamOpening();
                if (ReferenceEquals(Frame?.Content, this)) ShowServerOffline(serviceUrl);
                return;
            }
            ServerOfflineBanner.Visibility = Visibility.Collapsed;
            if (!ReferenceEquals(Frame?.Content, this))
            {
                ResetStreamOpening();
                return;
            }

            OpenPlayer(new StreamPlaybackRequest(stream, serviceUrl, _item.Name,
                _item, selectedVideoId));
            return;
        }

        await new ContentDialog
        {
            Title = "Stream cannot be played",
            Content = stream.Resolution.Label + ". Choose a native stream or configure a compatible streaming service.",
            CloseButtonText = "Choose another stream"
        }.ShowAsync();
        ResetStreamOpening();
    }

    private void OpenPlayer(object request)
    {
        try
        {
            if (Frame.Navigate(typeof(PlayerPage), request)) return;
            throw new InvalidOperationException("The player page could not be opened.");
        }
        catch (Exception exception)
        {
            ResetStreamOpening();
            StreamStatusText.Text = "Could not open player: " + exception.Message;
            DiagnosticsService.Current.Error("player-navigation", exception.ToString());
        }
    }

    private void ResetStreamOpening()
    {
        _isOpeningStream = false;
        StreamList.IsEnabled = true;
        LoadStreamsButton.IsEnabled = true;
    }
}
