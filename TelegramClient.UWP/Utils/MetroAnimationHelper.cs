using System;
using TelegramClient.UWP.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace TelegramClient.UWP.Utils
{
    /// <summary>
    /// Authentic Windows Phone 8.0 / 8.1 TurnstileFeather and Swivel transitions
    /// using hardware-accelerated 3D PlaneProjection (without Windows 10 vertical slides).
    /// </summary>
    public static class MetroAnimationHelper
    {
        private static readonly DependencyProperty ActiveStoryboardProperty =
            DependencyProperty.RegisterAttached("ActiveStoryboard", typeof(Storyboard), typeof(MetroAnimationHelper), new PropertyMetadata(null));

        private static DispatcherTimer _resumeStickersTimer;
        private static bool _isNavigating;

        private static void PauseStickersBriefly(int durationMs)
        {
            try
            {
                Controls.AnimatedStickerControl.PauseAll();
                if (_resumeStickersTimer == null)
                {
                    _resumeStickersTimer = new DispatcherTimer();
                    _resumeStickersTimer.Tick += (s, e) =>
                    {
                        _resumeStickersTimer.Stop();
                        try
                        {
                            if (!TelegramAppService.Instance.PowerSavingAnimations)
                                Controls.AnimatedStickerControl.ResumeAll();
                        }
                        catch { }
                    };
                }
                _resumeStickersTimer.Stop();
                _resumeStickersTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(180, durationMs + 30));
                _resumeStickersTimer.Start();
            }
            catch { }
        }

        private static void StopPreviousStoryboard(UIElement element)
        {
            if (element == null) return;
            if (element.GetValue(ActiveStoryboardProperty) is Storyboard prev)
            {
                try { prev.Stop(); } catch { }
                element.ClearValue(ActiveStoryboardProperty);
            }
        }

        private static void ResetTurnstileState(UIElement element)
        {
            if (element == null) return;
            StopPreviousStoryboard(element);
            element.Opacity = 1.0;
            if (element.Projection is PlaneProjection proj)
            {
                proj.RotationX = 0.0;
                proj.RotationY = 0.0;
                proj.LocalOffsetX = 0.0;
                proj.GlobalOffsetX = 0.0;
            }
        }

        public static void NavigateTurnstile(Frame frame, Type pageType, object parameter = null, bool clearBackStack = false)
        {
            if (frame == null || pageType == null) return;

            if (frame.Content == null || TelegramAppService.Instance.PowerSavingAnimations)
            {
                frame.Navigate(pageType, parameter, new SuppressNavigationTransitionInfo());
                if (clearBackStack)
                {
                    frame.BackStack.Clear();
                    App.UpdateBackButtonVisibility(frame);
                }
                return;
            }

            if (_isNavigating) return;
            _isNavigating = true;

            PlayTurnstileExit(frame.Content as UIElement, isBack: false, () =>
            {
                _isNavigating = false;
                try
                {
                    frame.Navigate(pageType, parameter, new SuppressNavigationTransitionInfo());
                    if (clearBackStack)
                    {
                        frame.BackStack.Clear();
                        App.UpdateBackButtonVisibility(frame);
                    }
                }
                catch { }
            });
        }

        public static bool GoBackTurnstile(Frame frame)
        {
            if (frame == null || !frame.CanGoBack) return false;

            if (TelegramAppService.Instance.PowerSavingAnimations || frame.Content == null)
            {
                frame.GoBack(new SuppressNavigationTransitionInfo());
                App.UpdateBackButtonVisibility(frame);
                return true;
            }

            if (_isNavigating) return true;
            _isNavigating = true;

            PlayTurnstileExit(frame.Content as UIElement, isBack: true, () =>
            {
                _isNavigating = false;
                try
                {
                    if (frame.CanGoBack)
                        frame.GoBack(new SuppressNavigationTransitionInfo());
                    App.UpdateBackButtonVisibility(frame);
                }
                catch { }
            });
            return true;
        }

        public static void PlayTurnstileExit(UIElement element, bool isBack, Action onComplete, int durationMs = 105)
        {
            if (element == null || TelegramAppService.Instance.PowerSavingAnimations)
            {
                ResetTurnstileState(element);
                onComplete?.Invoke();
                return;
            }

            StopPreviousStoryboard(element);

            var proj = element.Projection as PlaneProjection ?? new PlaneProjection();
            proj.CenterOfRotationX = 0.0;
            proj.CenterOfRotationY = 0.5;
            proj.LocalOffsetX = 0.0;
            proj.GlobalOffsetX = 0.0;
            proj.RotationX = 0.0;
            proj.RotationY = 0.0;
            element.Projection = proj;
            element.Opacity = 1.0;

            bool finished = false;
            DispatcherTimer guardTimer = null;

            void FinishOnce()
            {
                if (finished) return;
                finished = true;
                if (guardTimer != null)
                {
                    try { guardTimer.Stop(); } catch { }
                }
                ResetTurnstileState(element);
                onComplete?.Invoke();
            }

            var sb = new Storyboard();
            var rotAnim = new DoubleAnimation
            {
                From = 0.0,
                To = isBack ? -80.0 : 50.0,
                Duration = TimeSpan.FromMilliseconds(durationMs),
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseIn, Exponent = 4.5 }
            };
            Storyboard.SetTarget(rotAnim, proj);
            Storyboard.SetTargetProperty(rotAnim, "RotationY");
            sb.Children.Add(rotAnim);

            int fadeDelay = Math.Max(0, durationMs - 50);
            var opAnim = new DoubleAnimation
            {
                From = 1.0,
                To = 0.0,
                BeginTime = TimeSpan.FromMilliseconds(fadeDelay),
                Duration = TimeSpan.FromMilliseconds(Math.Min(50, durationMs))
            };
            Storyboard.SetTarget(opAnim, element);
            Storyboard.SetTargetProperty(opAnim, "Opacity");
            sb.Children.Add(opAnim);

            sb.Completed += (s, e) => FinishOnce();
            guardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs + 20) };
            guardTimer.Tick += (s, e) => FinishOnce();

            element.SetValue(ActiveStoryboardProperty, sb);
            guardTimer.Start();
            sb.Begin();
        }

        public static void PlayTurnstileEnter(UIElement element, bool isBack = false)
        {
            if (element == null) return;
            ResetTurnstileState(element);

            if (TelegramAppService.Instance.PowerSavingAnimations)
            {
                if (element is Page pPage && pPage.Content is Panel pRoot)
                {
                    foreach (var child in pRoot.Children)
                        ResetTurnstileState(child);
                }
                return;
            }

            int durMs = isBack ? 235 : 245;
            PauseStickersBriefly(durMs);

            if (element is Page page && page.Content is Panel rootPanel && rootPanel.Children.Count > 1 && rootPanel.Children.Count <= 6)
            {
                int staggerIdx = 0;
                for (int i = 0; i < rootPanel.Children.Count; i++)
                {
                    var child = rootPanel.Children[i];
                    if (child == null || child.Visibility != Visibility.Visible)
                    {
                        ResetTurnstileState(child);
                        continue;
                    }
                    PlaySingleTurnstileIn(child, isBack, durMs, staggerIdx * 22);
                    staggerIdx++;
                }
                if (staggerIdx > 0) return;
            }

            PlaySingleTurnstileIn(element, isBack, durMs, delayMs: 0);
        }

        private static void PlaySingleTurnstileIn(UIElement element, bool isBack, int durMs, int delayMs)
        {
            if (element == null) return;
            StopPreviousStoryboard(element);

            double fromAngle = isBack ? 50.0 : -80.0;
            var proj = element.Projection as PlaneProjection ?? new PlaneProjection();
            proj.CenterOfRotationX = 0.0;
            proj.CenterOfRotationY = 0.5;
            proj.LocalOffsetX = 0.0;
            proj.GlobalOffsetX = 0.0;
            proj.RotationX = 0.0;
            proj.RotationY = fromAngle;
            element.Projection = proj;
            element.Opacity = 0.0;

            var sb = new Storyboard();
            var rotAnim = new DoubleAnimation
            {
                From = fromAngle,
                To = 0.0,
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                Duration = TimeSpan.FromMilliseconds(durMs),
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5.5 }
            };
            Storyboard.SetTarget(rotAnim, proj);
            Storyboard.SetTargetProperty(rotAnim, "RotationY");
            sb.Children.Add(rotAnim);

            var opAnim = new DoubleAnimation
            {
                From = 0.0,
                To = 1.0,
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                Duration = TimeSpan.FromMilliseconds(35)
            };
            Storyboard.SetTarget(opAnim, element);
            Storyboard.SetTargetProperty(opAnim, "Opacity");
            sb.Children.Add(opAnim);

            sb.Completed += (s, e) =>
            {
                if (ReferenceEquals(element.GetValue(ActiveStoryboardProperty), sb))
                    element.ClearValue(ActiveStoryboardProperty);
                element.Opacity = 1.0;
                proj.RotationY = 0.0;
            };

            element.SetValue(ActiveStoryboardProperty, sb);
            sb.Begin();
        }

        public static void PlaySwivelPopup(UIElement element)
        {
            if (element == null) return;
            ResetTurnstileState(element);
            if (TelegramAppService.Instance.PowerSavingAnimations)
                return;

            var proj = element.Projection as PlaneProjection ?? new PlaneProjection();
            proj.CenterOfRotationX = 0.5;
            proj.CenterOfRotationY = 0.5;
            proj.LocalOffsetX = 0.0;
            proj.GlobalOffsetX = 0.0;
            proj.RotationY = 0.0;
            proj.RotationX = -65.0;
            element.Projection = proj;
            element.Opacity = 0.0;

            var sb = new Storyboard();
            var rotX = new DoubleAnimation
            {
                From = -65.0,
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(185),
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4.5 }
            };
            Storyboard.SetTarget(rotX, proj);
            Storyboard.SetTargetProperty(rotX, "RotationX");
            sb.Children.Add(rotX);

            var op = new DoubleAnimation
            {
                From = 0.0,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(30)
            };
            Storyboard.SetTarget(op, element);
            Storyboard.SetTargetProperty(op, "Opacity");
            sb.Children.Add(op);

            sb.Completed += (s, e) =>
            {
                if (ReferenceEquals(element.GetValue(ActiveStoryboardProperty), sb))
                    element.ClearValue(ActiveStoryboardProperty);
                element.Opacity = 1.0;
                proj.RotationX = 0.0;
            };

            element.SetValue(ActiveStoryboardProperty, sb);
            sb.Begin();
        }

        public static void PlayContinuumEnter(UIElement element, double offsetX = 0, double offsetY = 90, int durationMs = 200)
        {
            PlaySwivelPopup(element);
        }
    }
}
