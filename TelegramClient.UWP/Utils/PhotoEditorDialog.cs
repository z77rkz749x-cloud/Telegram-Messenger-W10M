using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;

namespace TelegramClient.UWP.Utils
{
    public static class PhotoEditorDialog
    {
        private sealed class PenStroke
        {
            public Color Color;
            public List<Point> NormalizedPoints = new List<Point>();
        }

        private static readonly Color[] PenPalette =
        {
            Color.FromArgb(255, 229, 57, 53),
            Color.FromArgb(255, 251, 140, 0),
            Color.FromArgb(255, 253, 216, 53),
            Color.FromArgb(255, 67, 160, 71),
            Color.FromArgb(255, 44, 165, 224),
            Color.FromArgb(255, 255, 255, 255)
        };

        public static async Task<byte[]> EditPhotoAsync(byte[] inputJpegBytes)
        {
            if (inputJpegBytes == null || inputJpegBytes.Length == 0)
                return null;

            int width = 0;
            int height = 0;
            byte[] baseBgra = null;

            using (var ms = new InMemoryRandomAccessStream())
            {
                await ms.WriteAsync(inputJpegBytes.AsBuffer());
                ms.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(ms);
                width = (int)decoder.PixelWidth;
                height = (int)decoder.PixelHeight;
                if (width <= 0 || height <= 0) return null;

                var px = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Ignore,
                    new BitmapTransform(),
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage);
                baseBgra = px.DetachPixelData();
                if (decoder.OrientedPixelWidth != decoder.PixelWidth)
                {
                    int tmp = width;
                    width = height;
                    height = tmp;
                }
            }

            if (baseBgra == null || baseBgra.Length < width * height * 4)
                return null;

            double dpiX = 96.0, dpiY = 96.0;
            double brightness = 0.0;
            double contrast = 0.0;
            bool drawMode = false;
            Color activeColor = PenPalette[0];
            var strokes = new List<PenStroke>();
            PenStroke activeStroke = null;
            Polyline activePolyline = null;

            var fgBrush = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black);
            var surfaceBrush = PeerUiHelper.GetThemeBrush("AppSurfaceBrush", Color.FromArgb(255, 245, 245, 245));
            var chromeBrush = PeerUiHelper.GetThemeBrush("AppChromeBrush", Color.FromArgb(255, 232, 232, 232));
            var accentBrush = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));

            var wb = new WriteableBitmap(width, height);
            var previewImg = new Image
            {
                Source = wb,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var drawCanvas = new Canvas
            {
                Background = new SolidColorBrush(Colors.Transparent),
                IsHitTestVisible = false
            };

            var canvasGrid = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 18, 18, 18)),
                Height = 250,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var imgWrap = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            imgWrap.Children.Add(previewImg);
            imgWrap.Children.Add(drawCanvas);
            canvasGrid.Children.Add(imgWrap);

            void SyncOverlayLayout()
            {
                double availW = canvasGrid.ActualWidth > 0 ? canvasGrid.ActualWidth : 300;
                double availH = canvasGrid.ActualHeight > 0 ? canvasGrid.ActualHeight : 250;
                double scale = Math.Min(availW / Math.Max(1, width), availH / Math.Max(1, height));
                double targetW = Math.Max(24, Math.Floor(width * scale));
                double targetH = Math.Max(24, Math.Floor(height * scale));
                imgWrap.Width = targetW;
                imgWrap.Height = targetH;
                previewImg.Width = targetW;
                previewImg.Height = targetH;
                drawCanvas.Width = targetW;
                drawCanvas.Height = targetH;
            }

            void RedrawBitmap()
            {
                if (wb.PixelWidth != width || wb.PixelHeight != height)
                {
                    wb = new WriteableBitmap(width, height);
                    previewImg.Source = wb;
                }
                byte[] outBuf = BuildAdjustedBuffer(baseBgra, width, height, brightness, contrast);
                using (var s = wb.PixelBuffer.AsStream())
                {
                    s.Position = 0;
                    s.Write(outBuf, 0, Math.Min(outBuf.Length, width * height * 4));
                }
                wb.Invalidate();
                SyncOverlayLayout();
            }

            void RebuildCanvasLines()
            {
                drawCanvas.Children.Clear();
                double cw = drawCanvas.Width > 0 ? drawCanvas.Width : 200;
                double ch = drawCanvas.Height > 0 ? drawCanvas.Height : 200;
                foreach (var st in strokes)
                {
                    var pl = new Polyline
                    {
                        Stroke = new SolidColorBrush(st.Color),
                        StrokeThickness = 4,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round
                    };
                    foreach (var p in st.NormalizedPoints)
                        pl.Points.Add(new Point(p.X * cw, p.Y * ch));
                    drawCanvas.Children.Add(pl);
                }
            }

            canvasGrid.SizeChanged += (s, ev) =>
            {
                SyncOverlayLayout();
                RebuildCanvasLines();
            };

            drawCanvas.PointerPressed += (s, ev) =>
            {
                if (!drawMode) return;
                ev.Handled = true;
                drawCanvas.CapturePointer(ev.Pointer);
                var pt = ev.GetCurrentPoint(drawCanvas).Position;
                double cw = Math.Max(1.0, drawCanvas.Width);
                double ch = Math.Max(1.0, drawCanvas.Height);
                activeStroke = new PenStroke { Color = activeColor };
                activeStroke.NormalizedPoints.Add(new Point(Clamp01(pt.X / cw), Clamp01(pt.Y / ch)));
                strokes.Add(activeStroke);

                activePolyline = new Polyline
                {
                    Stroke = new SolidColorBrush(activeColor),
                    StrokeThickness = 4,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
                activePolyline.Points.Add(pt);
                drawCanvas.Children.Add(activePolyline);
            };
            drawCanvas.PointerMoved += (s, ev) =>
            {
                if (!drawMode || activeStroke == null || activePolyline == null) return;
                ev.Handled = true;
                var pt = ev.GetCurrentPoint(drawCanvas).Position;
                double cw = Math.Max(1.0, drawCanvas.Width);
                double ch = Math.Max(1.0, drawCanvas.Height);
                activeStroke.NormalizedPoints.Add(new Point(Clamp01(pt.X / cw), Clamp01(pt.Y / ch)));
                activePolyline.Points.Add(pt);
            };
            drawCanvas.PointerReleased += (s, ev) =>
            {
                activeStroke = null;
                activePolyline = null;
                try { drawCanvas.ReleasePointerCaptures(); } catch { }
            };

            // Tool row 1: Rotate, Flip, Aspect crops
            var transformRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
            Button MakeToolBtn(string label) => new Button
            {
                Content = label,
                Background = chromeBrush,
                Foreground = fgBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 12
            };

            var rotateBtn = MakeToolBtn("\u21BB " + AppResources.Get("PhotoRotateBtn", "Rotate"));
            rotateBtn.Click += (s, ev) =>
            {
                (baseBgra, width, height) = Rotate90Clockwise(baseBgra, width, height);
                strokes.Clear();
                drawCanvas.Children.Clear();
                RedrawBitmap();
            };

            var flipBtn = MakeToolBtn("\u21C4 " + AppResources.Get("PhotoFlipBtn", "Flip"));
            flipBtn.Click += (s, ev) =>
            {
                baseBgra = FlipHorizontal(baseBgra, width, height);
                strokes.Clear();
                drawCanvas.Children.Clear();
                RedrawBitmap();
            };

            var crop11Btn = MakeToolBtn("1:1");
            crop11Btn.Click += (s, ev) =>
            {
                (baseBgra, width, height) = ApplyAspectCrop(baseBgra, width, height, 1.0);
                strokes.Clear();
                drawCanvas.Children.Clear();
                RedrawBitmap();
            };

            var crop43Btn = MakeToolBtn("4:3");
            crop43Btn.Click += (s, ev) =>
            {
                (baseBgra, width, height) = ApplyAspectCrop(baseBgra, width, height, 4.0 / 3.0);
                strokes.Clear();
                drawCanvas.Children.Clear();
                RedrawBitmap();
            };

            var crop169Btn = MakeToolBtn("16:9");
            crop169Btn.Click += (s, ev) =>
            {
                (baseBgra, width, height) = ApplyAspectCrop(baseBgra, width, height, 16.0 / 9.0);
                strokes.Clear();
                drawCanvas.Children.Clear();
                RedrawBitmap();
            };

            transformRow.Children.Add(rotateBtn);
            transformRow.Children.Add(flipBtn);
            transformRow.Children.Add(crop11Btn);
            transformRow.Children.Add(crop43Btn);
            transformRow.Children.Add(crop169Btn);

            // Tool row 2: Draw Pen + 6 colors + Undo
            var drawRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
            var drawToggleBtn = MakeToolBtn(AppResources.Get("PhotoDrawBtn", "Draw"));
            var colorHost = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
            var undoBtn = MakeToolBtn(AppResources.Get("PhotoUndoBtn", "Undo"));
            undoBtn.Visibility = Visibility.Collapsed;
            undoBtn.Click += (s, ev) =>
            {
                if (strokes.Count > 0)
                {
                    strokes.RemoveAt(strokes.Count - 1);
                    RebuildCanvasLines();
                }
            };

            var swatchBorders = new List<Border>();
            for (int c = 0; c < PenPalette.Length; c++)
            {
                var col = PenPalette[c];
                var sw = new Border
                {
                    Width = 24,
                    Height = 24,
                    Background = new SolidColorBrush(col),
                    BorderBrush = c == 0 ? accentBrush : new SolidColorBrush(Colors.Gray),
                    BorderThickness = new Thickness(c == 0 ? 2 : 1),
                    Margin = new Thickness(0, 0, 5, 0)
                };
                int swIdx = c;
                sw.Tapped += (s, ev) =>
                {
                    activeColor = col;
                    for (int k = 0; k < swatchBorders.Count; k++)
                    {
                        swatchBorders[k].BorderBrush = k == swIdx ? accentBrush : new SolidColorBrush(Colors.Gray);
                        swatchBorders[k].BorderThickness = new Thickness(k == swIdx ? 2 : 1);
                    }
                };
                swatchBorders.Add(sw);
                colorHost.Children.Add(sw);
            }

            drawToggleBtn.Click += (s, ev) =>
            {
                drawMode = !drawMode;
                drawCanvas.IsHitTestVisible = drawMode;
                drawToggleBtn.Background = drawMode ? accentBrush : chromeBrush;
                drawToggleBtn.Foreground = drawMode ? new SolidColorBrush(Colors.White) : fgBrush;
                colorHost.Visibility = drawMode ? Visibility.Visible : Visibility.Collapsed;
                undoBtn.Visibility = drawMode ? Visibility.Visible : Visibility.Collapsed;
            };

            drawRow.Children.Add(drawToggleBtn);
            drawRow.Children.Add(colorHost);
            drawRow.Children.Add(undoBtn);

            // Brightness & Contrast Sliders
            var brightLabel = new TextBlock
            {
                Text = AppResources.Get("PhotoBrightnessLabel", "Brightness"),
                FontSize = 12,
                Foreground = fgBrush
            };
            var brightSlider = new Slider
            {
                Minimum = -50,
                Maximum = 50,
                Value = 0,
                Foreground = accentBrush,
                Margin = new Thickness(0, -4, 0, 2)
            };
            brightSlider.ValueChanged += (s, ev) =>
            {
                brightness = ev.NewValue;
                RedrawBitmap();
            };

            var contrastLabel = new TextBlock
            {
                Text = AppResources.Get("PhotoContrastLabel", "Contrast"),
                FontSize = 12,
                Foreground = fgBrush
            };
            var contrastSlider = new Slider
            {
                Minimum = -50,
                Maximum = 50,
                Value = 0,
                Foreground = accentBrush,
                Margin = new Thickness(0, -4, 0, 0)
            };
            contrastSlider.ValueChanged += (s, ev) =>
            {
                contrast = ev.NewValue;
                RedrawBitmap();
            };

            RedrawBitmap();

            var rootStack = new StackPanel();
            rootStack.Children.Add(canvasGrid);
            rootStack.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = transformRow
            });
            rootStack.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = drawRow
            });
            rootStack.Children.Add(brightLabel);
            rootStack.Children.Add(brightSlider);
            rootStack.Children.Add(contrastLabel);
            rootStack.Children.Add(contrastSlider);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("PhotoEditorTitle", "Edit Photo"),
                Content = new ScrollViewer { MaxHeight = 500, Content = rootStack },
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary)
                return null;

            byte[] finalBgra = BuildAdjustedBuffer(baseBgra, width, height, brightness, contrast);
            int brushRadius = Math.Max(3, Math.Min(width, height) / 90);
            foreach (var st in strokes)
            {
                if (st.NormalizedPoints.Count == 0) continue;
                for (int p = 0; p < st.NormalizedPoints.Count; p++)
                {
                    int x1 = (int)Math.Round(st.NormalizedPoints[p].X * (width - 1));
                    int y1 = (int)Math.Round(st.NormalizedPoints[p].Y * (height - 1));
                    if (p == 0)
                        DrawDisc(finalBgra, width, height, x1, y1, brushRadius, st.Color);
                    else
                    {
                        int x0 = (int)Math.Round(st.NormalizedPoints[p - 1].X * (width - 1));
                        int y0 = (int)Math.Round(st.NormalizedPoints[p - 1].Y * (height - 1));
                        DrawSegment(finalBgra, width, height, x0, y0, x1, y1, brushRadius, st.Color);
                    }
                }
            }

            using (var outStream = new InMemoryRandomAccessStream())
            {
                var props = new BitmapPropertySet
                {
                    { "ImageQuality", new BitmapTypedValue(0.90f, PropertyType.Single) }
                };
                var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outStream, props);
                enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, dpiX, dpiY, finalBgra);
                await enc.FlushAsync();
                outStream.Seek(0);
                var result = new byte[outStream.Size];
                await outStream.AsStreamForRead().ReadAsync(result, 0, result.Length);
                return result;
            }
        }

        private static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

        private static byte ClampByte(double v) => v <= 0 ? (byte)0 : (v >= 255 ? (byte)255 : (byte)v);

        private static byte[] BuildAdjustedBuffer(byte[] src, int w, int h, double brightness, double contrast)
        {
            int len = w * h * 4;
            var dst = new byte[len];
            if (Math.Abs(brightness) < 0.5 && Math.Abs(contrast) < 0.5)
            {
                System.Buffer.BlockCopy(src, 0, dst, 0, len);
                return dst;
            }

            double factor = (contrast + 100.0) / 100.0;
            factor *= factor;
            double bOff = brightness * 2.2;

            var lut = new byte[256];
            for (int v = 0; v < 256; v++)
            {
                double val = ((v - 128.0) * factor) + 128.0 + bOff;
                lut[v] = ClampByte(val);
            }

            for (int i = 0; i < len; i += 4)
            {
                dst[i] = lut[src[i]];
                dst[i + 1] = lut[src[i + 1]];
                dst[i + 2] = lut[src[i + 2]];
                dst[i + 3] = 255;
            }
            return dst;
        }

        private static (byte[] buf, int newW, int newH) Rotate90Clockwise(byte[] src, int w, int h)
        {
            int newW = h;
            int newH = w;
            var dst = new byte[newW * newH * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int srcIdx = (y * w + x) * 4;
                    int nx = h - 1 - y;
                    int ny = x;
                    int dstIdx = (ny * newW + nx) * 4;
                    dst[dstIdx] = src[srcIdx];
                    dst[dstIdx + 1] = src[srcIdx + 1];
                    dst[dstIdx + 2] = src[srcIdx + 2];
                    dst[dstIdx + 3] = src[srcIdx + 3];
                }
            }
            return (dst, newW, newH);
        }

        private static byte[] FlipHorizontal(byte[] src, int w, int h)
        {
            var dst = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int srcIdx = (y * w + x) * 4;
                    int dstIdx = (y * w + (w - 1 - x)) * 4;
                    dst[dstIdx] = src[srcIdx];
                    dst[dstIdx + 1] = src[srcIdx + 1];
                    dst[dstIdx + 2] = src[srcIdx + 2];
                    dst[dstIdx + 3] = src[srcIdx + 3];
                }
            }
            return dst;
        }

        private static (byte[] buf, int newW, int newH) ApplyAspectCrop(byte[] src, int w, int h, double targetRatio)
        {
            if (w <= 8 || h <= 8) return (src, w, h);
            double curRatio = (double)w / h;
            int cropW = w;
            int cropH = h;
            if (curRatio > targetRatio)
                cropW = Math.Max(8, (int)Math.Round(h * targetRatio));
            else
                cropH = Math.Max(8, (int)Math.Round(w / targetRatio));

            int offX = Math.Max(0, (w - cropW) / 2);
            int offY = Math.Max(0, (h - cropH) / 2);
            var dst = new byte[cropW * cropH * 4];
            for (int y = 0; y < cropH; y++)
            {
                System.Buffer.BlockCopy(src, ((y + offY) * w + offX) * 4, dst, y * cropW * 4, cropW * 4);
            }
            return (dst, cropW, cropH);
        }

        private static void DrawSegment(byte[] buf, int w, int h, int x0, int y0, int x1, int y1, int radius, Color c)
        {
            int steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
            if (steps <= 0)
            {
                DrawDisc(buf, w, h, x0, y0, radius, c);
                return;
            }
            int stride = Math.Max(1, radius / 2);
            for (int i = 0; i <= steps; i += stride)
            {
                int x = x0 + (x1 - x0) * i / steps;
                int y = y0 + (y1 - y0) * i / steps;
                DrawDisc(buf, w, h, x, y, radius, c);
            }
            DrawDisc(buf, w, h, x1, y1, radius, c);
        }

        private static void DrawDisc(byte[] buf, int w, int height, int cx, int cy, int radius, Color c)
        {
            int r2 = radius * radius;
            int yMin = Math.Max(0, cy - radius);
            int yMax = Math.Min(height - 1, cy + radius);
            int xMin = Math.Max(0, cx - radius);
            int xMax = Math.Min(w - 1, cx + radius);
            for (int y = yMin; y <= yMax; y++)
            {
                int dy = y - cy;
                for (int x = xMin; x <= xMax; x++)
                {
                    int dx = x - cx;
                    if (dx * dx + dy * dy <= r2)
                    {
                        int idx = (y * w + x) * 4;
                        buf[idx] = c.B;
                        buf[idx + 1] = c.G;
                        buf[idx + 2] = c.R;
                        buf[idx + 3] = 255;
                    }
                }
            }
        }
    }
}
