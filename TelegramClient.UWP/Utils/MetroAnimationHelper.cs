using System;
using System.Runtime.CompilerServices;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace TelegramClient.UWP.Utils
{
    /// <summary>
    /// Ultra-snappy Windows Phone 8.0 / 8.1 Metro motion primitives using GPU TranslateTransform + Opacity.
    /// Zero offscreen 3D PlaneProjection allocations and zero blank-frame delays on navigation or Pivot swiping.
    /// </summary>
    public static class MetroAnimationHelper
    {
        private sealed class ActiveAnimState
        {
            public Storyboard Storyboard;
            public DispatcherTimer CleanupTimer;
            public RoutedEventHandler LoadedHandler;
        }

        private static readonly ConditionalWeakTable<UIElement, ActiveAnimState> _states = new ConditionalWeakTable<UIElement, ActiveAnimState>();

        public static void PlayTurnstileEnter(FrameworkElement element, bool backward = false, double durationMs = 115)
        {
            if (element == null) return;
            CancelPending(element);
            RunSlideFade(element, backward ? -24.0 : 28.0, 0.0, 0.62, durationMs);
        }

        public static void PlayContinuumEnter(UIElement element, double offsetX = 0.0, double offsetY = 16.0, double durationMs = 110)
        {
            if (element == null) return;
            CancelPending(element);
            RunSlideFade(element, offsetX, offsetY, 0.65, durationMs);
        }

        public static void PlaySwivelPopup(UIElement element, double durationMs = 115)
        {
            if (element == null) return;
            CancelPending(element);
            RunSlideFade(element, 0.0, 18.0, 0.60, durationMs);
        }

        private static void RunSlideFade(UIElement element, double offsetX, double offsetY, double startOpacity, double durationMs)
        {
            try
            {
                var st = GetOrCreateState(element);
                if (element.Projection != null)
                    element.Projection = null;

                var tt = new TranslateTransform { X = offsetX, Y = offsetY };
                element.RenderTransform = tt;
                element.Opacity = startOpacity;

                var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6.0 };
                var sb = new Storyboard();
                var dur = TimeSpan.FromMilliseconds(durationMs);

                if (Math.Abs(offsetX) > 0.1)
                {
                    var animX = new DoubleAnimation
                    {
                        From = offsetX,
                        To = 0.0,
                        Duration = dur,
                        EasingFunction = ease
                    };
                    Storyboard.SetTarget(animX, tt);
                    Storyboard.SetTargetProperty(animX, nameof(TranslateTransform.X));
                    sb.Children.Add(animX);
                }

                if (Math.Abs(offsetY) > 0.1)
                {
                    var animY = new DoubleAnimation
                    {
                        From = offsetY,
                        To = 0.0,
                        Duration = dur,
                        EasingFunction = ease
                    };
                    Storyboard.SetTarget(animY, tt);
                    Storyboard.SetTargetProperty(animY, nameof(TranslateTransform.Y));
                    sb.Children.Add(animY);
                }

                var opAnim = new DoubleAnimation
                {
                    From = startOpacity,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(Math.Max(70.0, durationMs * 0.85)),
                    EasingFunction = ease
                };
                Storyboard.SetTarget(opAnim, element);
                Storyboard.SetTargetProperty(opAnim, nameof(UIElement.Opacity));
                sb.Children.Add(opAnim);

                Action clearTransform = () =>
                {
                    if (st.CleanupTimer != null)
                    {
                        try { st.CleanupTimer.Stop(); } catch { }
                        st.CleanupTimer = null;
                    }
                    if (st.Storyboard != null)
                    {
                        try { st.Storyboard.Stop(); } catch { }
                        st.Storyboard = null;
                    }
                    try
                    {
                        if (element.RenderTransform == tt)
                            element.RenderTransform = null;
                        element.Opacity = 1.0;
                    }
                    catch { }
                };

                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs + 45) };
                timer.Tick += (s, e) => clearTransform();
                st.CleanupTimer = timer;
                st.Storyboard = sb;
                sb.Completed += (s, e) => clearTransform();

                timer.Start();
                sb.Begin();
            }
            catch
            {
                try
                {
                    element.Projection = null;
                    element.RenderTransform = null;
                    element.Opacity = 1.0;
                }
                catch { }
            }
        }

        private static ActiveAnimState GetOrCreateState(UIElement element)
        {
            if (!_states.TryGetValue(element, out var st))
            {
                st = new ActiveAnimState();
                _states.Add(element, st);
            }
            return st;
        }

        private static void CancelPending(UIElement element)
        {
            if (element == null || !_states.TryGetValue(element, out var st)) return;
            if (st.CleanupTimer != null)
            {
                try { st.CleanupTimer.Stop(); } catch { }
                st.CleanupTimer = null;
            }
            if (st.Storyboard != null)
            {
                try { st.Storyboard.Stop(); } catch { }
                st.Storyboard = null;
            }
            if (st.LoadedHandler != null && element is FrameworkElement fe)
            {
                try { fe.Loaded -= st.LoadedHandler; } catch { }
                st.LoadedHandler = null;
            }
        }
    }
}
