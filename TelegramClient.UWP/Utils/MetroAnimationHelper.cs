using System;
using System.Numerics;
using Windows.Foundation.Metadata;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace TelegramClient.UWP.Utils
{
    /// <summary>
    /// Authentic Windows Phone 8.0 / 8.1 Metro transitions rendered directly by the off-thread
    /// Windows.UI.Composition hardware compositor (with a UAP 10240 PlaneProjection fallback),
    /// eliminating frame-0 stutters, black flickers, and layout stalls.
    /// </summary>
    public static class MetroAnimationHelper
    {
        private static readonly bool HasComposition =
            ApiInformation.IsMethodPresent("Windows.UI.Xaml.Hosting.ElementCompositionPreview", "GetElementVisual");

        private static readonly DependencyProperty ActiveStoryboardProperty =
            DependencyProperty.RegisterAttached("ActiveStoryboard", typeof(Storyboard), typeof(MetroAnimationHelper), new PropertyMetadata(null));

        private static DispatcherTimer _resumeStickersTimer;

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
                        try { Controls.AnimatedStickerControl.ResumeAll(); } catch { }
                    };
                }
                _resumeStickersTimer.Stop();
                _resumeStickersTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(180, durationMs + 25));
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

        private static void EnsureParentPerspective(UIElement element, out float width, out float height)
        {
            var bounds = Window.Current != null ? Window.Current.Bounds : new Windows.Foundation.Rect(0, 0, 360, 640);
            float winW = bounds.Width > 1 ? (float)bounds.Width : 360f;
            float winH = bounds.Height > 1 ? (float)bounds.Height : 640f;

            var fe = element as FrameworkElement;
            width = fe != null && fe.ActualWidth > 1 ? (float)fe.ActualWidth : winW;
            height = fe != null && fe.ActualHeight > 1 ? (float)fe.ActualHeight : winH;

            var parent = VisualTreeHelper.GetParent(element) as UIElement;
            if (parent == null) return;

            var pFe = parent as FrameworkElement;
            float pw = pFe != null && pFe.ActualWidth > 1 ? (float)pFe.ActualWidth : winW;
            float ph = pFe != null && pFe.ActualHeight > 1 ? (float)pFe.ActualHeight : winH;

            var parentVisual = ElementCompositionPreview.GetElementVisual(parent);
            Matrix4x4 persp =
                Matrix4x4.CreateTranslation(-pw * 0.5f, -ph * 0.5f, 0f) *
                new Matrix4x4(
                    1f, 0f, 0f, 0f,
                    0f, 1f, 0f, 0f,
                    0f, 0f, 1f, -1f / 1000f,
                    0f, 0f, 0f, 1f) *
                Matrix4x4.CreateTranslation(pw * 0.5f, ph * 0.5f, 0f);
            parentVisual.TransformMatrix = persp;
        }

        public static void PlayTurnstileEnter(UIElement element, bool isBack = false)
        {
            if (element == null) return;
            StopPreviousStoryboard(element);
            int durMs = isBack ? 230 : 250;
            PauseStickersBriefly(durMs);

            if (HasComposition)
            {
                try
                {
                    EnsureParentPerspective(element, out _, out float h);
                    Visual visual = ElementCompositionPreview.GetElementVisual(element);
                    Compositor compositor = visual.Compositor;

                    visual.StopAnimation("RotationAngleInDegrees");
                    visual.StopAnimation("Opacity");
                    visual.StopAnimation("Offset");

                    visual.Offset = Vector3.Zero;
                    visual.CenterPoint = new Vector3(0f, h * 0.5f, 0f);
                    visual.RotationAxis = new Vector3(0f, 1f, 0f);

                    var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));

                    var rot = compositor.CreateScalarKeyFrameAnimation();
                    rot.Duration = TimeSpan.FromMilliseconds(durMs);
                    rot.InsertKeyFrame(0f, isBack ? -48f : 72f);
                    rot.InsertKeyFrame(1f, 0f, ease);
                    visual.StartAnimation("RotationAngleInDegrees", rot);

                    var op = compositor.CreateScalarKeyFrameAnimation();
                    op.Duration = TimeSpan.FromMilliseconds(isBack ? 28 : 35);
                    op.InsertKeyFrame(0f, isBack ? 0.25f : 0.0f);
                    op.InsertKeyFrame(1f, 1.0f);
                    visual.StartAnimation("Opacity", op);
                    return;
                }
                catch { }
            }

            // UAP 10240 PlaneProjection fallback (zero offset shift, keeps Projection attached)
            var proj = element.Projection as PlaneProjection ?? new PlaneProjection();
            proj.CenterOfRotationX = 0.0;
            proj.CenterOfRotationY = 0.5;
            proj.LocalOffsetX = 0.0;
            proj.GlobalOffsetX = 0.0;
            proj.RotationX = 0.0;
            proj.RotationY = isBack ? 48.0 : -72.0;
            element.Projection = proj;
            element.Opacity = isBack ? 0.25 : 0.0;

            var sb = new Storyboard();
            var rotAnim = new DoubleAnimation
            {
                From = isBack ? 48.0 : -72.0,
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(durMs),
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6.0 }
            };
            Storyboard.SetTarget(rotAnim, proj);
            Storyboard.SetTargetProperty(rotAnim, "RotationY");
            sb.Children.Add(rotAnim);

            var opAnim = new DoubleAnimation
            {
                From = isBack ? 0.25 : 0.0,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(isBack ? 28 : 35)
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
            StopPreviousStoryboard(element);
            if (element is FrameworkElement fe && (fe.ActualWidth < 1 || fe.ActualHeight < 1))
            {
                try { fe.UpdateLayout(); } catch { }
            }

            if (HasComposition)
            {
                try
                {
                    EnsureParentPerspective(element, out float w, out float h);
                    Visual visual = ElementCompositionPreview.GetElementVisual(element);
                    Compositor compositor = visual.Compositor;

                    visual.StopAnimation("RotationAngleInDegrees");
                    visual.StopAnimation("Opacity");

                    visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);
                    visual.RotationAxis = new Vector3(1f, 0f, 0f);

                    var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));

                    var rot = compositor.CreateScalarKeyFrameAnimation();
                    rot.Duration = TimeSpan.FromMilliseconds(175);
                    rot.InsertKeyFrame(0f, 50f);
                    rot.InsertKeyFrame(1f, 0f, ease);
                    visual.StartAnimation("RotationAngleInDegrees", rot);

                    var compOp = compositor.CreateScalarKeyFrameAnimation();
                    compOp.Duration = TimeSpan.FromMilliseconds(25);
                    compOp.InsertKeyFrame(0f, 0f);
                    compOp.InsertKeyFrame(1f, 1f);
                    visual.StartAnimation("Opacity", compOp);
                    return;
                }
                catch { }
            }

            var proj = element.Projection as PlaneProjection ?? new PlaneProjection();
            proj.CenterOfRotationX = 0.5;
            proj.CenterOfRotationY = 0.5;
            proj.RotationY = 0.0;
            proj.RotationX = -50.0;
            element.Projection = proj;
            element.Opacity = 0.0;

            var sb = new Storyboard();
            var rotX = new DoubleAnimation
            {
                From = -50.0,
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(175),
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 3.0 }
            };
            Storyboard.SetTarget(rotX, proj);
            Storyboard.SetTargetProperty(rotX, "RotationX");
            sb.Children.Add(rotX);

            var op = new DoubleAnimation
            {
                From = 0.0,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(25)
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
            if (element == null) return;
            StopPreviousStoryboard(element);

            if (HasComposition)
            {
                try
                {
                    Visual visual = ElementCompositionPreview.GetElementVisual(element);
                    Compositor compositor = visual.Compositor;

                    visual.StopAnimation("Offset");
                    visual.StopAnimation("Opacity");

                    var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));

                    var offsetAnim = compositor.CreateVector3KeyFrameAnimation();
                    offsetAnim.Duration = TimeSpan.FromMilliseconds(durationMs);
                    offsetAnim.InsertKeyFrame(0f, new Vector3((float)offsetX, (float)offsetY, 0f));
                    offsetAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
                    visual.StartAnimation("Offset", offsetAnim);

                    var opAnim = compositor.CreateScalarKeyFrameAnimation();
                    opAnim.Duration = TimeSpan.FromMilliseconds(Math.Max(60, durationMs / 2));
                    opAnim.InsertKeyFrame(0f, 0f);
                    opAnim.InsertKeyFrame(1f, 1f, ease);
                    visual.StartAnimation("Opacity", opAnim);
                    return;
                }
                catch { }
            }

            var tt = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
            tt.X = offsetX;
            tt.Y = offsetY;
            element.RenderTransform = tt;
            element.Opacity = 0.0;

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
                tt.X = 0.0;
                tt.Y = 0.0;
            };

            element.SetValue(ActiveStoryboardProperty, sb);
            sb.Begin();
        }
    }
}
