using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using TelegramClient.UWP.Media.Tgs;
using TelegramClient.UWP.Services;
using TL;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace TelegramClient.UWP.Controls
{
    /// <summary>
    /// Lightweight pure-C# .tgs animated sticker (and static sticker fallback) renderer for Windows 10 Mobile.
    /// All active instances share one static DispatcherTimer at ~24 fps and detach cleanly on Unloaded.
    /// </summary>
    public sealed class AnimatedStickerControl : Grid
    {
        private static readonly List<AnimatedStickerControl> ActiveControls = new List<AnimatedStickerControl>();
        private static DispatcherTimer s_sharedTimer;
        private static bool s_paused;

        private readonly Image _image;
        private DecodedTgsAnimation _anim;
        private WriteableBitmap _wb;
        private int _frameIndex;
        private long _lastFrameTicks;
        private int _loadGeneration;
        private bool _isLoaded;

        public AnimatedStickerControl()
        {
            _image = new Image { Stretch = Stretch.Uniform };
            Children.Add(_image);
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        public static readonly DependencyProperty DocumentMediaProperty =
            DependencyProperty.Register(nameof(DocumentMedia), typeof(object), typeof(AnimatedStickerControl),
                new PropertyMetadata(null, OnSourceChanged));

        public static readonly DependencyProperty FallbackSourceProperty =
            DependencyProperty.Register(nameof(FallbackSource), typeof(ImageSource), typeof(AnimatedStickerControl),
                new PropertyMetadata(null, OnFallbackChanged));

        public static readonly DependencyProperty TargetDecodeSizeProperty =
            DependencyProperty.Register(nameof(TargetDecodeSize), typeof(int), typeof(AnimatedStickerControl),
                new PropertyMetadata(96));

        public static readonly DependencyProperty AutoPlayProperty =
            DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(AnimatedStickerControl),
                new PropertyMetadata(true, OnAutoPlayChanged));

        public object DocumentMedia
        {
            get => GetValue(DocumentMediaProperty);
            set => SetValue(DocumentMediaProperty, value);
        }

        public ImageSource FallbackSource
        {
            get => (ImageSource)GetValue(FallbackSourceProperty);
            set => SetValue(FallbackSourceProperty, value);
        }

        public int TargetDecodeSize
        {
            get => (int)GetValue(TargetDecodeSizeProperty);
            set => SetValue(TargetDecodeSizeProperty, value);
        }

        public bool AutoPlay
        {
            get => (bool)GetValue(AutoPlayProperty);
            set => SetValue(AutoPlayProperty, value);
        }

        public static void PauseAll()
        {
            s_paused = true;
            if (s_sharedTimer != null) s_sharedTimer.Stop();
        }

        public static void ResumeAll()
        {
            s_paused = false;
            if (ActiveControls.Count > 0 && s_sharedTimer != null && !s_sharedTimer.IsEnabled)
                s_sharedTimer.Start();
        }

        private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((AnimatedStickerControl)d).ReloadSource();
        }

        private static void OnFallbackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var ctrl = (AnimatedStickerControl)d;
            if (ctrl._anim == null)
                ctrl._image.Source = e.NewValue as ImageSource;
        }

        private static void OnAutoPlayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((AnimatedStickerControl)d).UpdateRegistration();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = true;
            if (_anim == null && DocumentMedia is Document)
                ReloadSource();
            else
                UpdateRegistration();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;
            _loadGeneration++;
            Unregister(this);
            _anim = null;
            _wb = null;
            _image.Source = FallbackSource;
        }

        private async void ReloadSource()
        {
            int gen = ++_loadGeneration;
            _anim = null;
            _wb = null;
            _frameIndex = 0;
            Unregister(this);
            _image.Source = FallbackSource;

            var doc = DocumentMedia as Document;
            if (doc == null || !_isLoaded) return;

            bool isTgs = string.Equals(doc.mime_type, "application/x-tgsticker", StringComparison.OrdinalIgnoreCase);
            if (!isTgs)
            {
                if (FallbackSource == null)
                {
                    try
                    {
                        var bmp = await TelegramAppService.Instance.LoadStickerAsync(doc);
                        if (gen == _loadGeneration && _isLoaded && bmp != null && _anim == null)
                            _image.Source = bmp;
                    }
                    catch { }
                }
                return;
            }

            try
            {
                int sz = TargetDecodeSize;
                if (sz < 24) sz = 48;
                var decoded = await TelegramAppService.Instance.LoadAnimatedStickerAsync(doc, sz);
                if (gen != _loadGeneration || !_isLoaded || decoded == null || decoded.FrameCount <= 0)
                    return;

                _anim = decoded;
                _frameIndex = 0;
                _lastFrameTicks = Environment.TickCount;
                _wb = new WriteableBitmap(decoded.Width, decoded.Height);
                BlitFrame(0);
                _image.Source = _wb;
                UpdateRegistration();
            }
            catch
            {
                if (gen == _loadGeneration && _anim == null)
                    _image.Source = FallbackSource;
            }
        }

        private void BlitFrame(int idx)
        {
            if (_anim == null || _wb == null || _anim.FramesBgra == null) return;
            if (idx < 0 || idx >= _anim.FramesBgra.Length) return;
            byte[] frame = _anim.FramesBgra[idx];
            if (frame == null) return;
            using (var stream = _wb.PixelBuffer.AsStream())
            {
                stream.Seek(0, SeekOrigin.Begin);
                stream.Write(frame, 0, frame.Length);
            }
            _wb.Invalidate();
        }

        private void UpdateRegistration()
        {
            if (_isLoaded && AutoPlay && _anim != null && _anim.FrameCount > 1)
                Register(this);
            else
                Unregister(this);
        }

        private static void Register(AnimatedStickerControl ctrl)
        {
            if (!ActiveControls.Contains(ctrl))
                ActiveControls.Add(ctrl);

            if (s_sharedTimer == null)
            {
                s_sharedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(42) };
                s_sharedTimer.Tick += OnSharedTick;
            }
            if (!s_paused && !s_sharedTimer.IsEnabled)
                s_sharedTimer.Start();
        }

        private static void Unregister(AnimatedStickerControl ctrl)
        {
            ActiveControls.Remove(ctrl);
            if (ActiveControls.Count == 0 && s_sharedTimer != null && s_sharedTimer.IsEnabled)
                s_sharedTimer.Stop();
        }

        private static void OnSharedTick(object sender, object e)
        {
            if (s_paused || ActiveControls.Count == 0)
            {
                if (s_sharedTimer != null) s_sharedTimer.Stop();
                return;
            }

            long now = Environment.TickCount;
            for (int i = ActiveControls.Count - 1; i >= 0; i--)
            {
                var ctrl = ActiveControls[i];
                var anim = ctrl._anim;
                if (!ctrl._isLoaded || anim == null || anim.FrameCount <= 1 || ctrl._wb == null)
                {
                    ActiveControls.RemoveAt(i);
                    continue;
                }
                int intervalMs = anim.FrameRate > 0 ? Math.Max(34, 1000 / anim.FrameRate) : 42;
                long elapsed = unchecked(now - ctrl._lastFrameTicks);
                if (elapsed < 0 || elapsed >= intervalMs)
                {
                    ctrl._lastFrameTicks = now;
                    ctrl._frameIndex = (ctrl._frameIndex + 1) % anim.FrameCount;
                    ctrl.BlitFrame(ctrl._frameIndex);
                }
            }

            if (ActiveControls.Count == 0 && s_sharedTimer != null)
                s_sharedTimer.Stop();
        }
    }
}
