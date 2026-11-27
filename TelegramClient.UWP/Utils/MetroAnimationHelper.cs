using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace TelegramClient.UWP.Utils
{
    /// <summary>
    /// Classic Windows Phone 8.0 / 8.1 Metro motion primitives (Turnstile and Continuum).
    /// Always enabled for crisp, low-overhead UIKit-free native transitions on Lumia hardware.
    /// </summary>
    public static class MetroAnimationHelper
    {
        public static void PlayTurnstileEnter(UIElement element, double durationMs = 230)
        {
            if (element == null) return;
            try
            {
                if (!(element.Projection is PlaneProjection proj))
                {
                    proj = new PlaneProjection();
                    element.Projection = proj;
                }
                proj.CenterOfRotationX = 0.0;
                proj.CenterOfRotationY = 0.5;
                proj.RotationY = -22.0;
                element.Opacity = 0.08;

                var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4.2 };
                var sb = new Storyboard();

                var rotAnim = new DoubleAnimation
                {
                    From = -22.0,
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
                    From = 0.08,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(Math.Min(180, durationMs)),
                    EasingFunction = ease
                };
                Storyboard.SetTarget(opAnim, element);
                Storyboard.SetTargetProperty(opAnim, nameof(UIElement.Opacity));
                sb.Children.Add(opAnim);

                sb.Completed += (s, e) =>
                {
                    try
                    {
                        proj.RotationY = 0.0;
                        element.Opacity = 1.0;
                    }
                    catch { }
                };
                sb.Begin();
            }
            catch
            {
                try { element.Opacity = 1.0; } catch { }
            }
        }

        public static void PlayContinuumEnter(UIElement element, double offsetX = 0.0, double offsetY = 22.0, double durationMs = 200)
        {
            if (element == null) return;
            try
            {
                if (!(element.RenderTransform is TranslateTransform tt))
                {
                    tt = new TranslateTransform();
                    element.RenderTransform = tt;
                }
                tt.X = offsetX;
                tt.Y = offsetY;
                element.Opacity = 0.1;

                var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4.5 };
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
                    From = 0.1,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(Math.Min(160, durationMs)),
                    EasingFunction = ease
                };
                Storyboard.SetTarget(opAnim, element);
                Storyboard.SetTargetProperty(opAnim, nameof(UIElement.Opacity));
                sb.Children.Add(opAnim);

                sb.Completed += (s, e) =>
                {
                    try
                    {
                        tt.X = 0.0;
                        tt.Y = 0.0;
                        element.Opacity = 1.0;
                    }
                    catch { }
                };
                sb.Begin();
            }
            catch
            {
                try { element.Opacity = 1.0; } catch { }
            }
        }
    }
}
