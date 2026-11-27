using System;
using System.Threading.Tasks;
using TelegramClient.UWP.Resources;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Windows.UI.Popups;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace TelegramClient.UWP.Utils
{
    public static class ExternalDisplayHelper
    {
        private static int _projectedViewId;

        public static bool IsProjecting => _projectedViewId != 0;

        public static async Task ToggleProjectionAsync()
        {
            int mainViewId = 0;
            try { mainViewId = ApplicationView.GetForCurrentView().Id; } catch { }

            if (_projectedViewId != 0 && mainViewId != 0)
            {
                int stopId = _projectedViewId;
                _projectedViewId = 0;
                try
                {
                    await ProjectionManager.StopProjectingAsync(stopId, mainViewId);
                }
                catch { }
                return;
            }

            bool available = false;
            try { available = ProjectionManager.ProjectionDisplayAvailable; } catch { }

            if (!available || mainViewId == 0)
            {
                try
                {
                    var dlg = new MessageDialog(
                        AppResources.Get("NoExternalDisplayMsg", "Connect an external monitor or dock to extend the workspace onto a second screen."),
                        AppResources.Get("ExternalDisplayMenu", "External screen"));
                    await dlg.ShowAsync();
                }
                catch { }
                return;
            }

            try
            {
                var newView = CoreApplication.CreateNewView();
                int newViewId = 0;
                await newView.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    var frame = new Frame();
                    frame.Navigate(typeof(Views.ShellView));
                    Window.Current.Content = frame;
                    Window.Current.Activate();
                    newViewId = ApplicationView.GetForCurrentView().Id;
                });

                if (newViewId != 0)
                {
                    _projectedViewId = newViewId;
                    await ProjectionManager.StartProjectingAsync(newViewId, mainViewId);
                }
            }
            catch (Exception ex)
            {
                _projectedViewId = 0;
                Log.Write("ExternalDisplayHelper projection error: " + ex.Message);
            }
        }
    }
}
