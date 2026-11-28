using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using TelegramClient.UWP.Media;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace TelegramClient.UWP.Utils
{
    /// <summary>
    /// Flat Metro QR share card dialog powered by ZXing.Net and PngEncoder.
    /// </summary>
    public static class QrCardHelper
    {
        public static async Task ShowQrCardDialogAsync(string title, string subtitle, string url, string fileBaseName = "telegram_qr")
        {
            if (string.IsNullOrWhiteSpace(url))
                return;

            const int size = 264;
            byte[] rgbaBytes;
            WriteableBitmap wb;
            try
            {
                var hints = new Dictionary<EncodeHintType, object>
                {
                    [EncodeHintType.MARGIN] = 2,
                    [EncodeHintType.CHARACTER_SET] = "UTF-8"
                };
                var writer = new QRCodeWriter();
                BitMatrix matrix = writer.encode(url, BarcodeFormat.QR_CODE, size, size, hints);

                int w = matrix.Width;
                int h = matrix.Height;
                var bgra = new byte[w * h * 4];
                rgbaBytes = new byte[w * h * 4];

                // Dark Telegram navy modules on pure white card for maximum camera readability
                const byte modR = 12;
                const byte modG = 48;
                const byte modB = 74;

                for (int y = 0; y < h; y++)
                {
                    int rowOff = y * w * 4;
                    for (int x = 0; x < w; x++)
                    {
                        int off = rowOff + x * 4;
                        bool dark = matrix[x, y];
                        byte r = dark ? modR : (byte)255;
                        byte g = dark ? modG : (byte)255;
                        byte b = dark ? modB : (byte)255;

                        // UWP WriteableBitmap expects BGRA32
                        bgra[off] = b;
                        bgra[off + 1] = g;
                        bgra[off + 2] = r;
                        bgra[off + 3] = 255;

                        // PngEncoder expects RGBA32
                        rgbaBytes[off] = r;
                        rgbaBytes[off + 1] = g;
                        rgbaBytes[off + 2] = b;
                        rgbaBytes[off + 3] = 255;
                    }
                }

                wb = new WriteableBitmap(w, h);
                using (var stream = wb.PixelBuffer.AsStream())
                {
                    stream.Write(bgra, 0, bgra.Length);
                }
                wb.Invalidate();
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowMessageAsync(
                    AppResources.Get("Error", "Error"),
                    ex.Message);
                return;
            }

            var fgBrush = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            var subBrush = PeerUiHelper.GetThemeBrush("AppSecondaryForegroundBrush", Color.FromArgb(255, 160, 160, 160));
            var chromeBrush = PeerUiHelper.GetThemeBrush("AppChromeBrush", Color.FromArgb(255, 34, 34, 34));
            var accentBrush = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));

            var panel = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accentBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 10)
                });
            }

            // Sharp classic Metro card container (no rounded corners, no blur)
            var qrCard = new Border
            {
                Background = new SolidColorBrush(Colors.White),
                BorderBrush = accentBrush,
                BorderThickness = new Thickness(2),
                Padding = new Thickness(10),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12),
                Child = new Image
                {
                    Source = wb,
                    Width = 220,
                    Height = 220,
                    Stretch = Stretch.Uniform
                }
            };
            panel.Children.Add(qrCard);

            panel.Children.Add(new TextBlock
            {
                Text = url,
                FontSize = 13,
                Foreground = subBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var copyBtn = new Button
            {
                Content = AppResources.Get("CopyLink", "Copy link"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = chromeBrush,
                Foreground = fgBrush,
                BorderBrush = accentBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 8, 18, 8),
                FontSize = 14
            };
            copyBtn.Click += (_, __) =>
            {
                try
                {
                    var pkg = new DataPackage();
                    pkg.SetText(url);
                    Clipboard.SetContent(pkg);
                    copyBtn.Content = AppResources.Get("Copied", "Copied");
                }
                catch { }
            };
            panel.Children.Add(copyBtn);

            var dlg = new ContentDialog
            {
                Title = string.IsNullOrWhiteSpace(title) ? AppResources.Get("QrCodeBtn", "QR Code") : title,
                Content = panel,
                PrimaryButtonText = AppResources.Get("QrSaveImageBtn", "Save image"),
                SecondaryButtonText = AppResources.Get("Close", "Close")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                await SaveQrPngAsync(wb.PixelWidth, wb.PixelHeight, rgbaBytes, fileBaseName);
            }
        }

        private static async Task SaveQrPngAsync(int width, int height, byte[] rgbaBytes, string baseName)
        {
            try
            {
                string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(baseName) ? "telegram_qr" : baseName);
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                    SuggestedFileName = safeName
                };
                picker.FileTypeChoices.Add("PNG Image", new List<string> { ".png" });
                StorageFile file = await picker.PickSaveFileAsync();
                if (file == null)
                    return;

                byte[] png = PngEncoder.EncodeRgba(width, height, rgbaBytes);
                await FileIO.WriteBytesAsync(file, png);
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowMessageAsync(
                    AppResources.Get("Error", "Error"),
                    ex.Message);
            }
        }

        private static string SanitizeFileName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            var chars = name.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0)
                    chars[i] = '_';
            }
            string res = new string(chars).Trim('_');
            return string.IsNullOrEmpty(res) ? "telegram_qr" : res;
        }
    }
}
