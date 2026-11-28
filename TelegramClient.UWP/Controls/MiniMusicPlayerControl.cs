using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using TL;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace TelegramClient.UWP.Controls
{
    public sealed class MusicTrackEntry
    {
        public Peer Peer { get; set; }
        public int MessageId { get; set; }
        public Document Document { get; set; }
        public string Title { get; set; }
        public string Performer { get; set; }
        public int DurationSeconds { get; set; }
    }

    public sealed class MiniMusicPlayerControl : UserControl
    {
        private readonly MediaElement _player;
        private readonly Button _prevBtn;
        private readonly Button _playPauseBtn;
        private readonly TextBlock _playPauseGlyph;
        private readonly Button _nextBtn;
        private readonly Button _repeatBtn;
        private readonly TextBlock _repeatGlyph;
        private readonly Button _closeBtn;
        private readonly TextBlock _titleText;
        private readonly TextBlock _artistTimeText;
        private readonly Slider _progressSlider;
        private readonly DispatcherTimer _progressTimer;

        private readonly List<MusicTrackEntry> _queue = new List<MusicTrackEntry>();
        private int _index = -1;
        private bool _repeatOne;
        private bool _isPlaying;
        private bool _isLoading;
        private bool _updatingSlider;
        private int _playSeq;
        private IRandomAccessStream _activeStream;
        private SystemMediaTransportControls _smtc;

        public event EventHandler PlaybackStateChanged;

        public Peer CurrentPeer => (_index >= 0 && _index < _queue.Count) ? _queue[_index].Peer : null;
        public int CurrentMessageId => (_index >= 0 && _index < _queue.Count) ? _queue[_index].MessageId : 0;
        public bool IsPlaying => _isPlaying;

        public bool IsTrackCurrent(Peer peer, int messageId)
        {
            var cur = (_index >= 0 && _index < _queue.Count) ? _queue[_index] : null;
            if (cur == null || messageId <= 0 || cur.MessageId != messageId) return false;
            if (peer == null || cur.Peer == null) return cur.MessageId == messageId;
            return string.Equals(TelegramAppService.GetPeerKey(cur.Peer), TelegramAppService.GetPeerKey(peer), StringComparison.Ordinal);
        }

        public bool IsTrackPlaying(Peer peer, int messageId)
        {
            if (!_isPlaying && !_isLoading) return false;
            return IsTrackCurrent(peer, messageId);
        }

        public MiniMusicPlayerControl()
        {
            Visibility = Visibility.Collapsed;
            var outerBorder = new Border
            {
                Background = PeerUiHelper.GetThemeBrush("AppSurfaceBrush", Color.FromArgb(255, 245, 245, 245)),
                BorderBrush = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224)),
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(4, 2, 4, 2)
            };

            var fgBrush = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black);
            var subtleBrush = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 115, 115, 115));
            var accentBrush = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));

            _player = new MediaElement
            {
                AutoPlay = true,
                Width = 0,
                Height = 0,
                Opacity = 0,
                IsHitTestVisible = false
            };
            try { _player.AudioCategory = AudioCategory.Media; } catch { }
            _player.MediaOpened += Player_MediaOpened;
            _player.MediaEnded += Player_MediaEnded;
            _player.MediaFailed += Player_MediaFailed;
            _player.CurrentStateChanged += Player_CurrentStateChanged;

            var rootGrid = new Grid { Height = 46 };
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Prev
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Play/Pause
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Next
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Info + Slider
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Repeat
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Close

            _prevBtn = MakeIconButton("\uE892", accentBrush, 14, 34);
            _prevBtn.Click += (s, e) => _ = PlayPreviousAsync();
            Grid.SetColumn(_prevBtn, 0);

            _playPauseGlyph = new TextBlock
            {
                Text = "\uE768",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 16,
                Foreground = accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _playPauseBtn = new Button
            {
                Width = 36,
                Height = 40,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = _playPauseGlyph
            };
            _playPauseBtn.Click += (s, e) => TogglePlayPause();
            Grid.SetColumn(_playPauseBtn, 1);

            _nextBtn = MakeIconButton("\uE893", accentBrush, 14, 34);
            _nextBtn.Click += (s, e) => _ = PlayNextAsync(manual: true);
            Grid.SetColumn(_nextBtn, 2);

            var infoGrid = new Grid { Margin = new Thickness(4, 2, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _titleText = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = fgBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            _titleText.Tapped += Info_Tapped;
            Grid.SetRow(_titleText, 0);

            _artistTimeText = new TextBlock
            {
                FontSize = 11,
                Foreground = subtleBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            _artistTimeText.Tapped += Info_Tapped;
            Grid.SetRow(_artistTimeText, 1);

            _progressSlider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Height = 16,
                Margin = new Thickness(0, -4, 0, -4),
                IsThumbToolTipEnabled = false,
                Foreground = accentBrush
            };
            _progressSlider.ValueChanged += ProgressSlider_ValueChanged;
            Grid.SetRow(_progressSlider, 2);

            infoGrid.Children.Add(_titleText);
            infoGrid.Children.Add(_artistTimeText);
            infoGrid.Children.Add(_progressSlider);
            Grid.SetColumn(infoGrid, 3);

            _repeatGlyph = new TextBlock
            {
                Text = "\uE8EE",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = subtleBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _repeatBtn = new Button
            {
                Width = 34,
                Height = 40,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = _repeatGlyph
            };
            _repeatBtn.Click += (s, e) => ToggleRepeat();
            Grid.SetColumn(_repeatBtn, 4);

            _closeBtn = MakeIconButton("\uE711", subtleBrush, 13, 34);
            _closeBtn.Click += (s, e) => StopAndHide();
            Grid.SetColumn(_closeBtn, 5);

            rootGrid.Children.Add(_prevBtn);
            rootGrid.Children.Add(_playPauseBtn);
            rootGrid.Children.Add(_nextBtn);
            rootGrid.Children.Add(infoGrid);
            rootGrid.Children.Add(_repeatBtn);
            rootGrid.Children.Add(_closeBtn);
            rootGrid.Children.Add(_player);

            outerBorder.Child = rootGrid;
            Content = outerBorder;

            _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _progressTimer.Tick += ProgressTimer_Tick;

            InitSmtc();
        }

        private static Button MakeIconButton(string glyph, Brush fg, double fontSize, double width)
        {
            return new Button
            {
                Width = width,
                Height = 40,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = fontSize,
                    Foreground = fg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        private void InitSmtc()
        {
            try
            {
                _smtc = SystemMediaTransportControls.GetForCurrentView();
                if (_smtc == null) return;
                _smtc.IsEnabled = true;
                _smtc.IsPlayEnabled = true;
                _smtc.IsPauseEnabled = true;
                _smtc.IsNextEnabled = true;
                _smtc.IsPreviousEnabled = true;
                _smtc.ButtonPressed += Smtc_ButtonPressed;
            }
            catch { }
        }

        private void Smtc_ButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
        {
            Execute.BeginOnUIThread(() =>
            {
                switch (args.Button)
                {
                    case SystemMediaTransportControlsButton.Play:
                    case SystemMediaTransportControlsButton.Pause:
                        TogglePlayPause();
                        break;
                    case SystemMediaTransportControlsButton.Next:
                        _ = PlayNextAsync(manual: true);
                        break;
                    case SystemMediaTransportControlsButton.Previous:
                        _ = PlayPreviousAsync();
                        break;
                }
            });
        }

        public async Task PlayQueueAsync(IList<MusicTrackEntry> tracks, int startIndex)
        {
            if (tracks == null || tracks.Count == 0) return;
            _queue.Clear();
            for (int i = 0; i < tracks.Count; i++)
            {
                if (tracks[i]?.Document != null)
                    _queue.Add(tracks[i]);
            }
            if (_queue.Count == 0) return;
            if (startIndex < 0 || startIndex >= _queue.Count) startIndex = 0;
            await PlayIndexAsync(startIndex);
        }

        public void TogglePlayPause()
        {
            if (_index < 0 || _index >= _queue.Count) return;
            try
            {
                if (_isPlaying)
                {
                    _player.Pause();
                    _isPlaying = false;
                }
                else
                {
                    _player.Play();
                    _isPlaying = true;
                }
                UpdateUiLabels();
                NotifyStateChanged();
            }
            catch { }
        }

        public async Task PlayPreviousAsync()
        {
            if (_queue.Count == 0) return;
            try
            {
                if (_player.Position.TotalSeconds > 3.0 && _player.CanSeek)
                {
                    _player.Position = TimeSpan.Zero;
                    return;
                }
            }
            catch { }
            int prev = _index - 1;
            if (prev < 0) prev = _queue.Count - 1;
            await PlayIndexAsync(prev);
        }

        public async Task PlayNextAsync(bool manual = false)
        {
            if (_queue.Count == 0) return;
            if (_repeatOne && !manual && _index >= 0)
            {
                await PlayIndexAsync(_index);
                return;
            }
            int next = _index + 1;
            if (next >= _queue.Count)
            {
                if (!manual)
                {
                    StopCurrentMediaOnly();
                    UpdateUiLabels();
                    NotifyStateChanged();
                    return;
                }
                next = 0;
            }
            await PlayIndexAsync(next);
        }

        private void ToggleRepeat()
        {
            _repeatOne = !_repeatOne;
            var accent = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));
            var subtle = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 115, 115, 115));
            _repeatGlyph.Foreground = _repeatOne ? accent : subtle;
            _repeatGlyph.Text = _repeatOne ? "\uE8ED" : "\uE8EE";
        }

        public void StopAndHide()
        {
            Interlocked.Increment(ref _playSeq);
            StopCurrentMediaOnly();
            _queue.Clear();
            _index = -1;
            Visibility = Visibility.Collapsed;
            try
            {
                if (_smtc != null) _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            }
            catch { }
            NotifyStateChanged();
        }

        private void StopCurrentMediaOnly()
        {
            _isPlaying = false;
            _isLoading = false;
            _progressTimer.Stop();
            try { _player.Stop(); } catch { }
            try { _player.Source = null; } catch { }
            if (_activeStream != null)
            {
                try { _activeStream.Dispose(); } catch { }
                _activeStream = null;
            }
        }

        private async Task PlayIndexAsync(int targetIndex)
        {
            if (targetIndex < 0 || targetIndex >= _queue.Count) return;
            int seq = Interlocked.Increment(ref _playSeq);
            StopCurrentMediaOnly();

            _index = targetIndex;
            _isLoading = true;
            Visibility = Visibility.Visible;
            var track = _queue[targetIndex];
            _updatingSlider = true;
            _progressSlider.Value = 0;
            _progressSlider.Maximum = Math.Max(1, track.DurationSeconds);
            _updatingSlider = false;
            UpdateUiLabels();
            NotifyStateChanged();

            try
            {
                var (path, mime) = await TelegramAppService.Instance.GetVoiceOrAudioFileAsync(track.Document);
                if (seq != _playSeq) return;
                if (string.IsNullOrEmpty(path))
                {
                    _isLoading = false;
                    UpdateUiLabels();
                    NotifyStateChanged();
                    return;
                }

                var file = await StorageFile.GetFileFromPathAsync(path);
                if (seq != _playSeq) return;
                var stream = await file.OpenAsync(FileAccessMode.Read);
                if (seq != _playSeq)
                {
                    stream.Dispose();
                    return;
                }

                _activeStream = stream;
                _isLoading = false;
                _isPlaying = true;
                _player.SetSource(stream, string.IsNullOrEmpty(mime) ? "audio/mpeg" : mime);
                _player.Play();
                _progressTimer.Start();
                UpdateSmtcMetadata(track, true);
                UpdateUiLabels();
                NotifyStateChanged();
            }
            catch (Exception ex)
            {
                _isLoading = false;
                _isPlaying = false;
                Log.Write("MiniMusicPlayer error: " + ex.Message);
                UpdateUiLabels();
                NotifyStateChanged();
            }
        }

        private void UpdateSmtcMetadata(MusicTrackEntry track, bool playing)
        {
            try
            {
                if (_smtc == null || track == null) return;
                _smtc.PlaybackStatus = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
                var up = _smtc.DisplayUpdater;
                up.Type = MediaPlaybackType.Music;
                up.MusicProperties.Title = track.Title ?? AppResources.Get("AudioFile", "Audio track");
                up.MusicProperties.Artist = track.Performer ?? string.Empty;
                up.Update();
            }
            catch { }
        }

        private void UpdateUiLabels()
        {
            Background = PeerUiHelper.GetThemeBrush("AppSurfaceBrush", Color.FromArgb(255, 245, 245, 245));
            _titleText.Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black);
            _artistTimeText.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 115, 115, 115));

            var track = (_index >= 0 && _index < _queue.Count) ? _queue[_index] : null;
            if (track == null)
            {
                _titleText.Text = string.Empty;
                _artistTimeText.Text = string.Empty;
                return;
            }

            _titleText.Text = !string.IsNullOrWhiteSpace(track.Title) ? track.Title : AppResources.Get("AudioFile", "Audio");
            _playPauseGlyph.Text = _isPlaying ? "\uE769" : "\uE768";

            int posSec = 0;
            int totalSec = track.DurationSeconds;
            try
            {
                posSec = (int)Math.Max(0, _player.Position.TotalSeconds);
                if (_player.NaturalDuration.HasTimeSpan && _player.NaturalDuration.TimeSpan.TotalSeconds > 0)
                    totalSec = (int)Math.Round(_player.NaturalDuration.TimeSpan.TotalSeconds);
            }
            catch { }

            string timePart = PeerUiHelper.FormatDuration(posSec) + " / " + PeerUiHelper.FormatDuration(totalSec);
            string artist = track.Performer;
            _artistTimeText.Text = string.IsNullOrWhiteSpace(artist) ? timePart : (artist + " • " + timePart);

            if (_prevBtn != null) _prevBtn.IsEnabled = _queue.Count > 1;
            if (_nextBtn != null) _nextBtn.IsEnabled = _queue.Count > 1;
        }

        private void Player_MediaOpened(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_player.NaturalDuration.HasTimeSpan)
                {
                    double dur = Math.Max(1.0, _player.NaturalDuration.TimeSpan.TotalSeconds);
                    _updatingSlider = true;
                    _progressSlider.Maximum = dur;
                    _updatingSlider = false;
                }
                UpdateUiLabels();
            }
            catch { }
        }

        private void Player_MediaEnded(object sender, RoutedEventArgs e)
        {
            _ = PlayNextAsync(manual: false);
        }

        private void Player_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            Log.Write("MiniMusicPlayer MediaFailed: " + e.ErrorMessage);
            _isPlaying = false;
            _isLoading = false;
            UpdateUiLabels();
            NotifyStateChanged();
        }

        private void Player_CurrentStateChanged(object sender, RoutedEventArgs e)
        {
            try
            {
                bool nowPlaying = _player.CurrentState == MediaElementState.Playing || _player.CurrentState == MediaElementState.Buffering;
                if (_isPlaying != nowPlaying && !_isLoading)
                {
                    _isPlaying = nowPlaying;
                    UpdateUiLabels();
                    var track = (_index >= 0 && _index < _queue.Count) ? _queue[_index] : null;
                    UpdateSmtcMetadata(track, _isPlaying);
                    NotifyStateChanged();
                }
            }
            catch { }
        }

        private void ProgressTimer_Tick(object sender, object e)
        {
            if (!_isPlaying) return;
            try
            {
                _updatingSlider = true;
                double pos = _player.Position.TotalSeconds;
                if (_progressSlider.Maximum < pos) _progressSlider.Maximum = Math.Max(1.0, pos);
                _progressSlider.Value = pos;
            }
            catch { }
            finally
            {
                _updatingSlider = false;
            }
            UpdateUiLabels();
        }

        private void ProgressSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_updatingSlider) return;
            try
            {
                if (_player.CanSeek)
                    _player.Position = TimeSpan.FromSeconds(Math.Max(0, e.NewValue));
            }
            catch { }
        }

        private void Info_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            var peer = CurrentPeer;
            if (peer != null)
                App.NavigateToPeer(peer);
        }

        private void NotifyStateChanged()
        {
            try { PlaybackStateChanged?.Invoke(this, EventArgs.Empty); } catch { }
        }
    }
}
