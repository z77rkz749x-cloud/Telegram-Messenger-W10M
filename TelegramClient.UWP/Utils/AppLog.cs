using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.Storage;
using Windows.UI.Core;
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
    }
}
