using System;
using System.Runtime.CompilerServices;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace TelegramClient.UWP.Utils
{
    /// <summary>
    /// Classic Windows Phone 8.0 / 8.1 Metro motion primitives (Turnstile and Continuum).
    /// Animates after first layout pass and strips transient Projection/RenderTransform upon completion
    /// so zero 3D offscreen layers remain attached to scrolling lists or overlays.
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

        public static void PlayTurnstileEnter(FrameworkElement element, bool backward = false, double durationMs = 210)
        {
            if (element == null) return;
            CancelPending(element);

            if (element.ActualWidth <= 0)
            {
                var st = GetOrCreateState(element);
                element.Opacity = 0.02;
                RoutedEventHandler onLoaded = null;
                onLoaded = (s, e) =>
                {
                    element.Loaded -= onLoaded;
                    st.LoadedHandler = null;
                    RunTurnstileInternal(element, backward, durationMs);
                };
                st.LoadedHandler = onLoaded;
                element.Loaded += onLoaded;
                return;
            }

            RunTurnstileInternal(element, backward, durationMs);
        }

        private static void RunTurnstileInternal(UIElement element, bool backward, double durationMs)
        {
            try
            {
                CancelPending(element);
                var st = GetOrCreateState(element);

                double startAngle = backward ? 18.0 : -24.0;
                var proj = new PlaneProjection
                {
                    CenterOfRotationX = 0.0,
                    CenterOfRotationY = 0.5,
                    RotationY = startAngle
                };
                element.Projection = proj;
                element.Opacity = 0.12;

                var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5.0 };
                var sb = new Storyboard();

                var rotAnim = new DoubleAnimation
                {
                    From = startAngle,
                    To = 0.0,
                    Duration = TimeSpan.FromMilliseconds(durationMs),
                    EasingFunction = ease,
                    EnableDependentAnimation = false
                };
                Storyboard.SetTarget(rotAnim, proj);
                Storyboard.SetTargetProperty(rotAnim, nameof(PlaneProjection.RotationY));
                sb.Children.Add(rotAnim);

                var opAnim = new DoubleAnimation
                {
                    From = 0.12,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(Math.Min(160.0, durationMs)),
                    EasingFunction = ease
                };
                Storyboard.SetTarget(opAnim, element);
                Storyboard.SetTargetProperty(opAnim, nameof(UIElement.Opacity));
                sb.Children.Add(opAnim);

                Action clearProjection = () =>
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
                        if (element.Projection == proj)
                            element.Projection = null;
                        element.Opacity = 1.0;
                    }
                    catch { }
                };

                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs + 90) };
                timer.Tick += (s, e) => clearProjection();
                st.CleanupTimer = timer;
                st.Storyboard = sb;
                sb.Completed += (s, e) => clearProjection();

                timer.Start();
                sb.Begin();
            }
            catch
            {
                try
                {
                    element.Projection = null;
                    element.Opacity = 1.0;
                }
                catch { }
            }
        }

        public static void PlayContinuumEnter(UIElement element, double offsetX = 0.0, double offsetY = 20.0, double durationMs = 180)
        {
            if (element == null) return;
            try
            {
                CancelPending(element);
                var st = GetOrCreateState(element);

                var tt = new TranslateTransform { X = offsetX, Y = offsetY };
                element.RenderTransform = tt;
                element.Opacity = 0.14;

                var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4.6 };
                var sb = new Storyboard();

                if (Math.Abs(offsetX) > 0.1)
                {
                    var animX = new DoubleAnimation
                    {
                        From = offsetX,
                        To = 0.0,
                        Duration = TimeSpan.FromMilliseconds(durationMs),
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
                        Duration = TimeSpan.FromMilliseconds(durationMs),
                        EasingFunction = ease
                    };
                    Storyboard.SetTarget(animY, tt);
                    Storyboard.SetTargetProperty(animY, nameof(TranslateTransform.Y));
                    sb.Children.Add(animY);
                }

                var opAnim = new DoubleAnimation
                {
                    From = 0.14,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(Math.Min(150.0, durationMs)),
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

                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs + 80) };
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
                    element.RenderTransform = null;
                    element.Opacity = 1.0;
                }
                catch { }
            }
        }

        public static void PlaySwivelPopup(UIElement element, double durationMs = 165)
        {
            if (element == null) return;
            try
            {
                CancelPending(element);
                var st = GetOrCreateState(element);

                var proj = new PlaneProjection
                {
                    CenterOfRotationX = 0.5,
                    CenterOfRotationY = 0.35,
                    RotationX = -16.0
                };
                element.Projection = proj;
                element.Opacity = 0.08;

                var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4.5 };
                var sb = new Storyboard();

                var rotX = new DoubleAnimation
                {
                    From = -16.0,
                    To = 0.0,
                    Duration = TimeSpan.FromMilliseconds(durationMs),
                    EasingFunction = ease,
                    EnableDependentAnimation = false
                };
                Storyboard.SetTarget(rotX, proj);
                Storyboard.SetTargetProperty(rotX, nameof(PlaneProjection.RotationX));
                sb.Children.Add(rotX);

                var op = new DoubleAnimation
                {
                    From = 0.08,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(durationMs),
                    EasingFunction = ease
                };
                Storyboard.SetTarget(op, element);
                Storyboard.SetTargetProperty(op, nameof(UIElement.Opacity));
                sb.Children.Add(op);

                Action clearProj = () =>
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
                        if (element.Projection == proj)
                            element.Projection = null;
                        element.Opacity = 1.0;
                    }
                    catch { }
                };

                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs + 80) };
                timer.Tick += (s, e) => clearProj();
                st.CleanupTimer = timer;
                st.Storyboard = sb;
                sb.Completed += (s, e) => clearProj();

                timer.Start();
                sb.Begin();
            }
            catch
            {
                try
                {
                    element.Projection = null;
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
