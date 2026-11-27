using System;
using System.Collections.Generic;
using TelegramClient.UWP.Utils;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace TelegramClient.UWP.Controls
{
    /// <summary>
    /// Lightweight Metro particle burst overlay used for Telegram Message Effects.
    /// </summary>
    public sealed class MessageEffectOverlayControl : Canvas
    {
        private sealed class Particle
        {
            public UIElement Element;
            public TranslateTransform Transform;
            public double X;
            public double Y;
            public double Vx;
            public double Vy;
            public int AgeMs;
            public int LifeMs;
        }

        private readonly List<Particle> _particles = new List<Particle>(32);
        private readonly Random _rng = new Random();
        private DispatcherTimer _timer;
        private long _lastTicks;

        public MessageEffectOverlayControl()
        {
            IsHitTestVisible = false;
            Background = new SolidColorBrush(Colors.Transparent);
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
        }

        public void PlayEffect(string emoticon)
        {
            if (string.IsNullOrWhiteSpace(emoticon)) emoticon = "🔥";

            double w = ActualWidth > 40 ? ActualWidth : 400.0;
            double h = ActualHeight > 40 ? ActualHeight : 680.0;
            double originX = w * 0.55;
            double originY = h * 0.72;

            Windows.UI.Xaml.Media.Imaging.BitmapImage emojiBmp = null;
            try
            {
                var tokens = EmojiHelper.Tokenize(emoticon);
                if (tokens != null && tokens.Count > 0 && tokens[0].IsEmoji)
                    emojiBmp = EmojiHelper.GetEmojiBitmap(tokens[0].Hex, jumbo: true);
            }
            catch { }

            while (_particles.Count > 24)
            {
                var oldest = _particles[0];
                _particles.RemoveAt(0);
                Children.Remove(oldest.Element);
            }

            const int BurstCount = 16;
            for (int i = 0; i < BurstCount; i++)
            {
                double size = 20.0 + _rng.Next(0, 14);
                UIElement visual;
                if (emojiBmp != null)
                {
                    visual = new Image
                    {
                        Source = emojiBmp,
                        Width = size,
                        Height = size,
                        Stretch = Stretch.Uniform
                    };
                }
                else
                {
                    visual = new TextBlock
                    {
                        Text = emoticon,
                        FontSize = size,
                        IsHitTestVisible = false
                    };
                }

                double angle = -Math.PI * (0.15 + 0.70 * _rng.NextDouble());
                double speed = 220.0 + _rng.NextDouble() * 340.0;
                var tt = new TranslateTransform
                {
                    X = originX + (_rng.NextDouble() - 0.5) * 44.0,
                    Y = originY + (_rng.NextDouble() - 0.5) * 28.0
                };
                visual.RenderTransform = tt;
                Children.Add(visual);

                _particles.Add(new Particle
                {
                    Element = visual,
                    Transform = tt,
                    X = tt.X,
                    Y = tt.Y,
                    Vx = Math.Cos(angle) * speed,
                    Vy = Math.Sin(angle) * speed,
                    AgeMs = 0,
                    LifeMs = 700 + _rng.Next(0, 260)
                });
            }

            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                _timer.Tick += OnTick;
            }
            _lastTicks = Environment.TickCount;
            if (!_timer.IsEnabled)
                _timer.Start();
        }

        private void OnTick(object sender, object e)
        {
            long now = Environment.TickCount;
            long dtMs = unchecked(now - _lastTicks);
            if (dtMs <= 0 || dtMs > 120) dtMs = 33;
            _lastTicks = now;
            double dt = dtMs / 1000.0;

            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                var p = _particles[i];
                p.AgeMs += (int)dtMs;
                if (p.AgeMs >= p.LifeMs)
                {
                    Children.Remove(p.Element);
                    _particles.RemoveAt(i);
                    continue;
                }

                p.Vy += 680.0 * dt;
                p.Vx *= (1.0 - 0.8 * dt);
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Transform.X = p.X;
                p.Transform.Y = p.Y;

                double progress = p.AgeMs / (double)p.LifeMs;
                p.Element.Opacity = progress < 0.6 ? 1.0 : Math.Max(0.0, (1.0 - progress) / 0.4);
            }

            if (_particles.Count == 0 && _timer != null)
                _timer.Stop();
        }
    }
}
