using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using TL;
using Windows.ApplicationModel.Core;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace TelegramClient.UWP.Utils
{
    public static class Constants
    {
        public const int ApiId = 26694252;
        public const string ApiHash = "838f24f914941e5f40df36369b0c1fab";
        public const string IsAuthorizedKey = "IsAuthorized";
    }

    public static class Log
    {
        private const int MaxEntries = 300;
        private static readonly object _sync = new object();
        private static readonly Queue<string> _entries = new Queue<string>(MaxEntries);

        public static void Write(string message)
        {
            if (message == null) return;
            var line = string.Format(CultureInfo.InvariantCulture, "[{0:HH:mm:ss.fff}] {1}", DateTime.Now, message);
            Debug.WriteLine(line);
            lock (_sync)
            {
                if (_entries.Count >= MaxEntries)
                {
                    _entries.Dequeue();
                }
                _entries.Enqueue(line);
            }
        }

        public static IList<string> GetRecentLogs()
        {
            lock (_sync)
            {
                return new List<string>(_entries);
            }
        }
    }

    public static class Execute
    {
        public static CoreDispatcher UIDispatcher { get; set; }
        public static bool IsForegroundApp { get; set; }

        private static CoreDispatcher ResolveDispatcher()
        {
            if (UIDispatcher != null) return UIDispatcher;
            try
            {
                UIDispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
            }
            catch
            {
            }
            return UIDispatcher;
        }

        public static void BeginOnUIThread(Action action)
        {
            if (action == null) return;
            var dispatcher = ResolveDispatcher();
            if (dispatcher == null)
            {
                action();
                return;
            }
            _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try { action(); }
                catch (Exception ex) { Log.Write("UI action error: " + ex); }
            });
        }

        public static void BeginOnUIThread(Func<Task> func)
        {
            if (func == null) return;
            var dispatcher = ResolveDispatcher();
            if (dispatcher == null)
            {
                _ = func();
                return;
            }
            _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                try { await func(); }
                catch (Exception ex) { Log.Write("UI async action error: " + ex); }
            });
        }

        public static Task RunOnUIAsync(Action action)
        {
            if (action == null) return Task.CompletedTask;
            var dispatcher = ResolveDispatcher();
            if (dispatcher == null || dispatcher.HasThreadAccess)
            {
                action();
                return Task.CompletedTask;
            }
            var tcs = new TaskCompletionSource<bool>();
            _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    action();
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public static Task<T> RunOnUIAsync<T>(Func<T> func)
        {
            if (func == null) return Task.FromResult(default(T));
            var dispatcher = ResolveDispatcher();
            if (dispatcher == null || dispatcher.HasThreadAccess)
            {
                return Task.FromResult(func());
            }
            var tcs = new TaskCompletionSource<T>();
            _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    tcs.TrySetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public static void BeginOnThreadPool(Action action)
        {
            if (action == null) return;
            _ = Task.Run(() =>
            {
                try { action(); }
                catch (Exception ex) { Log.Write("ThreadPool action error: " + ex); }
            });
        }
    }

    public static class SettingsHelper
    {
        public static object GetValue(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            var values = ApplicationData.Current.LocalSettings.Values;
            object val;
            return values.TryGetValue(key, out val) ? val : null;
        }

        public static T GetValue<T>(string key, T defaultValue = default(T))
        {
            var raw = GetValue(key);
            if (raw == null) return defaultValue;
            if (raw is T typed) return typed;
            try
            {
                return (T)Convert.ChangeType(raw, typeof(T), CultureInfo.InvariantCulture);
            }
            catch
            {
                return defaultValue;
            }
        }

        public static void SetValue(string key, object value)
        {
            if (string.IsNullOrEmpty(key)) return;
            var values = ApplicationData.Current.LocalSettings.Values;
            if (value == null) values.Remove(key);
            else values[key] = value;
        }

        public static void RemoveValue(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            ApplicationData.Current.LocalSettings.Values.Remove(key);
        }
    }

    public static class UiDialogHelper
    {
        private static bool _isShowing;

        public static async Task<ContentDialogResult> ShowSafeAsync(ContentDialog dialog)
        {
            if (dialog == null || _isShowing) return ContentDialogResult.None;
            _isShowing = true;
            try
            {
                return await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                Log.Write("ContentDialog warning: " + ex.Message);
                return ContentDialogResult.None;
            }
            finally
            {
                _isShowing = false;
            }
        }

        public static Task ShowMessageAsync(string title, string message)
        {
            return ShowSafeAsync(new ContentDialog
            {
                Title = title ?? string.Empty,
                Content = message ?? string.Empty,
                PrimaryButtonText = Resources.AppResources.Get("Ok", "OK")
            });
        }

        public static async Task<bool> ShowFeaturedStickersDialogAsync()
        {
            bool installedAny = false;
            try
            {
                var svc = Services.TelegramAppService.Instance;
                var featured = await svc.GetFeaturedStickerSetsAsync();
                var installed = await svc.GetInstalledStickerSetsAsync();
                var installedIds = new HashSet<long>();
                if (installed != null)
                {
                    foreach (var s in installed)
                    {
                        if (s != null) installedIds.Add(s.id);
                    }
                }

                if (featured == null || featured.Length == 0)
                {
                    await ShowSafeAsync(new ContentDialog
                    {
                        Title = Resources.AppResources.Get("FeaturedStickersLabel", "Популярные стикеры"),
                        Content = Resources.AppResources.Get("NoStickerPacks", "Наборы стикеров не найдены."),
                        PrimaryButtonText = Resources.AppResources.Get("Ok", "OK")
                    });
                    return false;
                }

                var panel = new StackPanel();
                int count = 0;
                foreach (var covered in featured)
                {
                    var st = covered?.Set;
                    if (st == null) continue;
                    if (++count > 24) break;

                    Document previewDoc = (covered as StickerSetCovered)?.cover as Document
                        ?? (covered as StickerSetMultiCovered)?.covers?.OfType<Document>().FirstOrDefault();

                    var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    if (previewDoc != null)
                    {
                        var animCtrl = new Controls.AnimatedStickerControl
                        {
                            DocumentMedia = previewDoc,
                            TargetDecodeSize = 56,
                            Width = 42,
                            Height = 42,
                            Margin = new Thickness(0, 0, 10, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetColumn(animCtrl, 0);
                        row.Children.Add(animCtrl);
                    }

                    var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                    infoStack.Children.Add(new TextBlock
                    {
                        Text = st.title ?? st.short_name ?? "Stickers",
                        FontSize = 15,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    infoStack.Children.Add(new TextBlock
                    {
                        Text = string.Format(CultureInfo.InvariantCulture, "{0} {1}", st.count, Resources.AppResources.Get("StickersCountUnit", "шт.")),
                        FontSize = 12,
                        Opacity = 0.65
                    });
                    Grid.SetColumn(infoStack, 1);
                    row.Children.Add(infoStack);

                    bool already = installedIds.Contains(st.id);
                    var addBtn = new Button
                    {
                        Content = already
                            ? Resources.AppResources.Get("AddedLabel", "Добавлено")
                            : Resources.AppResources.Get("AddStickerPackBtn", "Добавить"),
                        IsEnabled = !already,
                        Padding = new Thickness(10, 4, 10, 4),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var captured = st;
                    addBtn.Click += async (s, a) =>
                    {
                        addBtn.IsEnabled = false;
                        try
                        {
                            if (await svc.InstallStickerSetAsync(captured))
                            {
                                installedAny = true;
                                addBtn.Content = Resources.AppResources.Get("AddedLabel", "Добавлено");
                            }
                            else
                            {
                                addBtn.IsEnabled = true;
                            }
                        }
                        catch
                        {
                            addBtn.IsEnabled = true;
                        }
                    };
                    Grid.SetColumn(addBtn, 2);
                    row.Children.Add(addBtn);
                    panel.Children.Add(row);
                }

                await ShowSafeAsync(new ContentDialog
                {
                    Title = Resources.AppResources.Get("FeaturedStickersLabel", "Популярные стикеры"),
                    Content = new ScrollViewer { Content = panel, MaxHeight = 360 },
                    PrimaryButtonText = Resources.AppResources.Get("Close", "Закрыть")
                });
            }
            catch (Exception ex)
            {
                Log.Write("FeaturedStickers error: " + ex.Message);
            }
            return installedAny;
        }
    }
}
