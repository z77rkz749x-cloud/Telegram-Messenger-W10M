using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Page = Windows.UI.Xaml.Controls.Page;

namespace TelegramClient.UWP.Views
{
    public sealed partial class StorageView : Page
    {
        private bool _initializing;
        private Dictionary<StorageCategory, StorageCategoryStats> _latestStats;
        private int _lastLocEpoch = -1;

        public StorageView()
        {
            _initializing = true;
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            Loc.MarkTreeUpToDate(this);
            _lastLocEpoch = Loc.CurrentCultureEpoch;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);

            _initializing = true;
            if (_lastLocEpoch != Loc.CurrentCultureEpoch)
            {
                _lastLocEpoch = Loc.CurrentCultureEpoch;
                Loc.RefreshTree(this);
            }

            var days = TelegramAppService.Instance.KeepMediaDays.ToString(CultureInfo.InvariantCulture);
            foreach (ComboBoxItem item in KeepMediaComboBox.Items)
            {
                if (string.Equals(item.Tag as string, days, StringComparison.Ordinal))
                {
                    KeepMediaComboBox.SelectedItem = item;
                    break;
                }
            }
            if (KeepMediaComboBox.SelectedIndex < 0)
                KeepMediaComboBox.SelectedIndex = 2;

            _initializing = false;
            UpdateClearButtonState();
            await ReloadStatsAsync();
        }

        private async Task ReloadStatsAsync()
        {
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                var breakdown = await TelegramAppService.Instance.GetStorageBreakdownAsync();
                _latestStats = breakdown ?? new Dictionary<StorageCategory, StorageCategoryStats>();
                RenderBreakdown(_latestStats);
            }
            catch { }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void RenderBreakdown(Dictionary<StorageCategory, StorageCategoryStats> map)
        {
            var photos = GetStats(map, StorageCategory.Photos);
            var videos = GetStats(map, StorageCategory.VideosAndGifs);
            var voice = GetStats(map, StorageCategory.VoiceAndAudio);
            var docs = GetStats(map, StorageCategory.Documents);
            var avatars = GetStats(map, StorageCategory.AvatarsAndStickers);

            long totalBytes = photos.TotalBytes + videos.TotalBytes + voice.TotalBytes + docs.TotalBytes + avatars.TotalBytes;
            int totalFiles = photos.FileCount + videos.FileCount + voice.FileCount + docs.FileCount + avatars.FileCount;

            TotalSizeText.Text = PeerUiHelper.FormatFileSize(totalBytes, showZero: true);
            TotalFilesText.Text = totalFiles > 0
                ? AppResources.Format("CachedFilesFmt", "{0} files · {1}", totalFiles, PeerUiHelper.FormatFileSize(totalBytes, showZero: true))
                : AppResources.Get("StorageEmptyLabel", "Storage cache is empty");

            PhotosSubText.Text = FormatCategorySub(photos);
            VideosSubText.Text = FormatCategorySub(videos);
            VoiceSubText.Text = FormatCategorySub(voice);
            DocsSubText.Text = FormatCategorySub(docs);
            AvatarsSubText.Text = FormatCategorySub(avatars);

            if (totalBytes <= 0)
            {
                PhotosCol.Width = new GridLength(0, GridUnitType.Pixel);
                VideosCol.Width = new GridLength(0, GridUnitType.Pixel);
                VoiceCol.Width = new GridLength(0, GridUnitType.Pixel);
                DocsCol.Width = new GridLength(0, GridUnitType.Pixel);
                AvatarsCol.Width = new GridLength(0, GridUnitType.Pixel);
                EmptyCol.Width = new GridLength(1, GridUnitType.Star);
            }
            else
            {
                PhotosCol.Width = MakeSegmentWidth(photos.TotalBytes, totalBytes);
                VideosCol.Width = MakeSegmentWidth(videos.TotalBytes, totalBytes);
                VoiceCol.Width = MakeSegmentWidth(voice.TotalBytes, totalBytes);
                DocsCol.Width = MakeSegmentWidth(docs.TotalBytes, totalBytes);
                AvatarsCol.Width = MakeSegmentWidth(avatars.TotalBytes, totalBytes);
                EmptyCol.Width = new GridLength(0, GridUnitType.Pixel);
            }

            UpdateClearButtonState();
        }

        private static GridLength MakeSegmentWidth(long bytes, long totalBytes)
        {
            if (bytes <= 0 || totalBytes <= 0)
                return new GridLength(0, GridUnitType.Pixel);
            return new GridLength(Math.Max(1.0, Math.Round((double)bytes * 1000.0 / totalBytes)), GridUnitType.Star);
        }

        private static StorageCategoryStats GetStats(Dictionary<StorageCategory, StorageCategoryStats> map, StorageCategory cat)
        {
            if (map != null && map.TryGetValue(cat, out var stats) && stats != null)
                return stats;
            return new StorageCategoryStats { Category = cat, FileCount = 0, TotalBytes = 0 };
        }

        private static string FormatCategorySub(StorageCategoryStats s)
        {
            if (s.FileCount <= 0 && s.TotalBytes <= 0)
                return PeerUiHelper.FormatFileSize(0, showZero: true);
            return AppResources.Format("CachedFilesFmt", "{0} files · {1}", s.FileCount, PeerUiHelper.FormatFileSize(s.TotalBytes));
        }

        private void UpdateClearButtonState()
        {
            if (ClearSelectedButton == null) return;
            var selected = GetSelectedCategories();
            long selectedBytes = 0;
            if (_latestStats != null)
            {
                foreach (var cat in selected)
                {
                    if (_latestStats.TryGetValue(cat, out var stats) && stats != null)
                        selectedBytes += stats.TotalBytes;
                }
            }

            var baseLabel = AppResources.Get("ClearSelectedCache", "Clear Selected");
            ClearSelectedButton.Content = selectedBytes > 0
                ? (baseLabel + " · " + PeerUiHelper.FormatFileSize(selectedBytes))
                : baseLabel;
            ClearSelectedButton.IsEnabled = selected.Count > 0 && selectedBytes > 0;
        }

        private HashSet<StorageCategory> GetSelectedCategories()
        {
            var set = new HashSet<StorageCategory>();
            if (PhotosSwitch != null && PhotosSwitch.IsOn) set.Add(StorageCategory.Photos);
            if (VideosSwitch != null && VideosSwitch.IsOn) set.Add(StorageCategory.VideosAndGifs);
            if (VoiceSwitch != null && VoiceSwitch.IsOn) set.Add(StorageCategory.VoiceAndAudio);
            if (DocsSwitch != null && DocsSwitch.IsOn) set.Add(StorageCategory.Documents);
            if (AvatarsSwitch != null && AvatarsSwitch.IsOn) set.Add(StorageCategory.AvatarsAndStickers);
            return set;
        }

        private void CategorySwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            UpdateClearButtonState();
        }

        private async void KeepMediaComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (KeepMediaComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int days))
            {
                TelegramAppService.Instance.KeepMediaDays = days;
                if (days > 0)
                {
                    await TelegramAppService.Instance.PruneExpiredCacheAsync();
                    await ReloadStatsAsync();
                }
            }
        }

        private async void ClearSelectedButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = GetSelectedCategories();
            if (selected.Count == 0) return;

            ClearSelectedButton.IsEnabled = false;
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                await TelegramAppService.Instance.ClearStorageCategoriesAsync(selected);
                await ReloadStatsAsync();
            }
            catch { }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
                UpdateClearButtonState();
            }
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await ReloadStatsAsync();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.GoBackTurnstile(Frame);
        }
    }
}
