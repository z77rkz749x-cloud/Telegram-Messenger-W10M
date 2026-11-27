using System;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace TelegramClient.UWP.Utils
{
    /// <summary>
    /// Authentic Windows Phone 8.0 / 8.1 Metro transitions faithfully ported from
    /// TelegramTurnstileTransition &amp; Storyboards, synchronized with CompositionTarget.Rendering
    /// so layout completes cleanly before frame 1 and GPUs never drop the opening rotation frames.
    /// </summary>
    public static class MetroAnimationHelper
    {
        private static readonly DependencyProperty ActiveStoryboardProperty =
            DependencyProperty.RegisterAttached("ActiveStoryboard", typeof(Storyboard), typeof(MetroAnimationHelper), new PropertyMetadata(null));

        private static readonly DependencyProperty PendingTokenProperty =
            DependencyProperty.RegisterAttached("PendingToken", typeof(int), typeof(MetroAnimationHelper), new PropertyMetadata(0));

        private static void StopPrevious(UIElement element)
        {
            if (element == null) return;
            if (element.GetValue(ActiveStoryboardProperty) is Storyboard prev)
            {
                try { prev.Stop(); } catch { }
                element.ClearValue(ActiveStoryboardProperty);
            }
        }

        private static void RunOnFirstRender(UIElement element, Action startAction)
        {
            int token = (int)element.GetValue(PendingTokenProperty) + 1;
            element.SetValue(PendingTokenProperty, token);

            bool started = false;
            EventHandler<object> onRender = null;
            DispatcherTimer fallbackTimer = null;

            void ExecuteOnce()
            {
                if (started) return;
                started = true;
                if (onRender != null) CompositionTarget.Rendering -= onRender;
                if (fallbackTimer != null) fallbackTimer.Stop();
                if ((int)element.GetValue(PendingTokenProperty) != token) return;
                startAction();
            }

            onRender = (s, e) => ExecuteOnce();
            CompositionTarget.Rendering += onRender;

            fallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(95) };
            fallbackTimer.Tick += (s, e) => ExecuteOnce();
            fallbackTimer.Start();
        }

        public static void PlayTurnstileEnter(UIElement element, bool isBack = false)
        {
            if (element == null) return;
            StopPrevious(element);

            var proj = new PlaneProjection
            {
                CenterOfRotationX = 0.0,
                RotationY = isBack ? 50.0 : -80.0,
                LocalOffsetX = isBack ? 0.0 : 200.0,
                GlobalOffsetX = isBack ? -60.0 : 0.0
            };
            element.Projection = proj;
            element.Opacity = 0.0;

            RunOnFirstRender(element, () =>
            {
                if (!ReferenceEquals(element.Projection, proj))
                    element.Projection = proj;

                var sb = new Storyboard();
                int durMs = isBack ? 310 : 330;

                if (isBack)
                {
                    var rot = new DoubleAnimationUsingKeyFrames();
                    rot.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 50.0 });
                    rot.KeyFrames.Add(new EasingDoubleKeyFrame
                    {
                        KeyTime = TimeSpan.FromMilliseconds(durMs),
                        Value = 0.0,
                        EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6.0 }
                    });
                    Storyboard.SetTarget(rot, proj);
                    Storyboard.SetTargetProperty(rot, "RotationY");
                    sb.Children.Add(rot);

                    var gx = new DoubleAnimationUsingKeyFrames();
                    gx.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = -60.0 });
                    gx.KeyFrames.Add(new EasingDoubleKeyFrame
                    {
                        KeyTime = TimeSpan.FromMilliseconds(durMs),
                        Value = 0.0,
                        EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6.0 }
                    });
                    Storyboard.SetTarget(gx, proj);
                    Storyboard.SetTargetProperty(gx, "GlobalOffsetX");
                    sb.Children.Add(gx);
                }
                else
                {
                    var rot = new DoubleAnimationUsingKeyFrames();
                    rot.KeyFrames.Add(new SplineDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = -80.0 });
                    rot.KeyFrames.Add(new SplineDoubleKeyFrame
                    {
                        KeyTime = TimeSpan.FromMilliseconds(durMs),
                        Value = 0.0,
                        KeySpline = new KeySpline { ControlPoint1 = new Point(0.1, 0.9), ControlPoint2 = new Point(0.2, 1.0) }
                    });
                    Storyboard.SetTarget(rot, proj);
                    Storyboard.SetTargetProperty(rot, "RotationY");
                    sb.Children.Add(rot);

                    var lx = new DoubleAnimationUsingKeyFrames();
                    lx.KeyFrames.Add(new SplineDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 200.0 });
                    lx.KeyFrames.Add(new SplineDoubleKeyFrame
                    {
                        KeyTime = TimeSpan.FromMilliseconds(durMs),
                        Value = 0.0,
                        KeySpline = new KeySpline { ControlPoint1 = new Point(0.1, 0.9), ControlPoint2 = new Point(0.2, 1.0) }
                    });
                    Storyboard.SetTarget(lx, proj);
                    Storyboard.SetTargetProperty(lx, "LocalOffsetX");
                    sb.Children.Add(lx);
                }

                var op = new DoubleAnimationUsingKeyFrames();
                op.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.0 });
                op.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(12), Value = 1.0 });
                Storyboard.SetTarget(op, element);
                Storyboard.SetTargetProperty(op, "Opacity");
                sb.Children.Add(op);

                sb.Completed += (s, e) =>
                {
                    if (ReferenceEquals(element.GetValue(ActiveStoryboardProperty), sb))
                        element.ClearValue(ActiveStoryboardProperty);
                    element.Opacity = 1.0;
                    element.Projection = null;
                };

                element.SetValue(ActiveStoryboardProperty, sb);
                sb.Begin();
            });
        }

        public static void PlaySwivelPopup(UIElement element)
        {
            if (element == null) return;
            StopPrevious(element);

            var proj = new PlaneProjection { CenterOfRotationY = 0.5, RotationX = -60.0 };
            element.Projection = proj;
            element.Opacity = 0.0;

            var sb = new Storyboard();

            var rotX = new DoubleAnimationUsingKeyFrames();
            rotX.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = -60.0 });
            rotX.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(185),
                Value = 0.0,
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 3.0 }
            });
            Storyboard.SetTarget(rotX, proj);
            Storyboard.SetTargetProperty(rotX, "RotationX");
            sb.Children.Add(rotX);

            var op = new DoubleAnimationUsingKeyFrames();
            op.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.0 });
            op.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(24), Value = 1.0 });
            Storyboard.SetTarget(op, element);
            Storyboard.SetTargetProperty(op, "Opacity");
            sb.Children.Add(op);

            sb.Completed += (s, e) =>
            {
                if (ReferenceEquals(element.GetValue(ActiveStoryboardProperty), sb))
                    element.ClearValue(ActiveStoryboardProperty);
                element.Opacity = 1.0;
                element.Projection = null;
            };

            element.SetValue(ActiveStoryboardProperty, sb);
            sb.Begin();
        }

        public static void PlayContinuumEnter(UIElement element, double offsetX = 0, double offsetY = 90, int durationMs = 230)
        {
            if (element == null) return;
            StopPrevious(element);

            var tt = new TranslateTransform { X = offsetX, Y = offsetY };
            element.RenderTransform = tt;
            element.Opacity = 0.0;

            RunOnFirstRender(element, () =>
            {
                var sb = new Storyboard();
                var moveEase = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 3.0 };
                var fadeEase = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6.0 };

                if (Math.Abs(offsetX) > 0.1)
                {
                    var ax = new DoubleAnimation
                    {
                        From = offsetX,
                        To = 0.0,
                        Duration = TimeSpan.FromMilliseconds(durationMs),
                        EasingFunction = moveEase
                    };
                    Storyboard.SetTarget(ax, tt);
                    Storyboard.SetTargetProperty(ax, "X");
                    sb.Children.Add(ax);
                }

                if (Math.Abs(offsetY) > 0.1)
                {
                    var ay = new DoubleAnimation
                    {
                        From = offsetY,
                        To = 0.0,
                        Duration = TimeSpan.FromMilliseconds(durationMs),
                        EasingFunction = moveEase
                    };
                    Storyboard.SetTarget(ay, tt);
                    Storyboard.SetTargetProperty(ay, "Y");
                    sb.Children.Add(ay);
                }

                var op = new DoubleAnimation
                {
                    From = 0.0,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(durationMs),
                    EasingFunction = fadeEase
                };
                Storyboard.SetTarget(op, element);
                Storyboard.SetTargetProperty(op, "Opacity");
                sb.Children.Add(op);

                sb.Completed += (s, e) =>
                {
                    if (ReferenceEquals(element.GetValue(ActiveStoryboardProperty), sb))
                        element.ClearValue(ActiveStoryboardProperty);
                    element.Opacity = 1.0;
                    element.RenderTransform = null;
                };

                element.SetValue(ActiveStoryboardProperty, sb);
                sb.Begin();
            });
        }
    }
}
