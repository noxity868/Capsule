using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>Drag a rectangle over the screen, then read its text with the offline Windows OCR.</summary>
internal static class ScreenOcr
{
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, SizeImage;
        public int XPels, YPels; public uint ClrUsed, ClrImportant;
    }

    public static bool IsOpen { get; private set; }

    /// <summary>Screen pixels of the chosen rectangle, or null when cancelled.</summary>
    public static async Task<Int32Rect?> SelectAsync(string hint)
    {
        if (IsOpen) return null;
        IsOpen = true;
        try
        {
            var done = new TaskCompletionSource<Int32Rect?>();
            var canvas = new Canvas();
            var shade = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0));
            Rectangle top = new() { Fill = shade }, bottom = new Rectangle { Fill = shade }, left = new Rectangle { Fill = shade }, right = new Rectangle { Fill = shade };
            var frame = new Rectangle { Stroke = new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)), StrokeThickness = 2, Visibility = Visibility.Collapsed };
            var label = new Border { Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x10, 0x10, 0x14)), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 12, 6),
                Child = new TextBlock { Text = hint, Foreground = Brushes.White, FontSize = 14 } };
            foreach (var r in new UIElement[] { top, bottom, left, right, frame, label }) canvas.Children.Add(r);
            var sheet = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize, Background = Brushes.Transparent,
                Topmost = true, ShowInTaskbar = false, Cursor = Cursors.Cross, Width = 200, Height = 200, Content = canvas,
            };
            void Cover()
            {
                var hwnd = new WindowInteropHelper(sheet).Handle;
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79), 0);
            }
            sheet.SourceInitialized += (_, _) => Cover();
            sheet.Loaded += (_, _) =>
            {
                Cover();
                Layout(sheet, top, bottom, left, right, null);
                Canvas.SetLeft(label, (sheet.ActualWidth - label.ActualWidth) / 2);
                Canvas.SetTop(label, 40);
            };
            Point? start = null;
            Native.POINT startPx = default;
            sheet.MouseLeftButtonDown += (_, e) =>
            {
                start = e.GetPosition(sheet);
                Native.GetCursorPos(out startPx);
                sheet.CaptureMouse();
                label.Visibility = Visibility.Collapsed;
            };
            sheet.MouseMove += (_, e) =>
            {
                if (start is not { } s || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(sheet);
                var rect = new Rect(s, p);
                frame.Visibility = Visibility.Visible;
                Canvas.SetLeft(frame, rect.X); Canvas.SetTop(frame, rect.Y);
                frame.Width = rect.Width; frame.Height = rect.Height;
                Layout(sheet, top, bottom, left, right, rect);
            };
            sheet.MouseLeftButtonUp += (_, _) =>
            {
                if (start is null || !Native.GetCursorPos(out var endPx)) { done.TrySetResult(null); return; }
                int x = Math.Min(startPx.X, endPx.X), y = Math.Min(startPx.Y, endPx.Y);
                int w = Math.Abs(endPx.X - startPx.X), h = Math.Abs(endPx.Y - startPx.Y);
                done.TrySetResult(w >= 6 && h >= 6 ? new Int32Rect(x, y, w, h) : null);
            };
            sheet.MouseRightButtonUp += (_, _) => done.TrySetResult(null);
            sheet.KeyDown += (_, e) => { if (e.Key == Key.Escape) done.TrySetResult(null); };
            sheet.Deactivated += (_, _) => done.TrySetResult(null);
            sheet.Closed += (_, _) => done.TrySetResult(null);
            sheet.Show();
            sheet.Activate();
            sheet.Focus();
            var result = await done.Task;
            sheet.Close();
            return result;
        }
        catch (Exception ex) { Storage.Log(ex); return null; }
        finally { IsOpen = false; }
    }

    private static void Layout(Window sheet, Rectangle top, Rectangle bottom, Rectangle left, Rectangle right, Rect? hole)
    {
        double w = sheet.ActualWidth, h = sheet.ActualHeight;
        var r = hole ?? new Rect(0, 0, 0, 0);
        void Put(Rectangle rect, double x, double y, double rw, double rh)
        {
            Canvas.SetLeft(rect, x); Canvas.SetTop(rect, y);
            rect.Width = Math.Max(0, rw); rect.Height = Math.Max(0, rh);
        }
        if (hole is null) { Put(top, 0, 0, w, h); Put(bottom, 0, 0, 0, 0); Put(left, 0, 0, 0, 0); Put(right, 0, 0, 0, 0); return; }
        Put(top, 0, 0, w, r.Top);
        Put(bottom, 0, r.Bottom, w, h - r.Bottom);
        Put(left, 0, r.Top, r.Left, r.Height);
        Put(right, r.Right, r.Top, w - r.Right, r.Height);
    }

    private static byte[] Capture(Int32Rect r)
    {
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, r.Width, r.Height);
        var old = SelectObject(memory, bitmap);
        try
        {
            BitBlt(memory, 0, 0, r.Width, r.Height, screen, r.X, r.Y, 0x00CC0020 | 0x40000000); // SRCCOPY | CAPTUREBLT
            SelectObject(memory, old);
            var info = new BitmapInfo { Size = (uint)Marshal.SizeOf<BitmapInfo>(), Width = r.Width, Height = -r.Height, Planes = 1, BitCount = 32 };
            var bits = new byte[r.Width * r.Height * 4];
            GetDIBits(memory, bitmap, 0, (uint)r.Height, bits, ref info, 0);
            for (int i = 3; i < bits.Length; i += 4) bits[i] = 255;
            return bits;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public enum Outcome { Ok, NoLanguage, Empty, Failed }

    /// <summary>Recognises the selected language and English text; falls back to whatever OCR language is installed.</summary>
    public static async Task<(Outcome Result, string Text)> RecognizeAsync(Int32Rect r, string preferred)
    {
        try
        {
            var pixels = Capture(r);
            int w = r.Width, h = r.Height;
            // Small selections read better when enlarged, within the engine's limit.
            double scale = Math.Min(3, Math.Max(1, 60.0 / Math.Min(w, h)));
            scale = Math.Min(scale, OcrEngine.MaxImageDimension / (double)Math.Max(w, h));
            using var source = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
            SoftwareBitmap bitmap = source;
            if (scale > 1.05)
            {
                w = (int)(w * scale); h = (int)(h * scale);
                bitmap = await ResizeAsync(source, w, h);
            }
            using (bitmap == source ? null : bitmap)
            {
                var engines = Engines(preferred);
                if (engines.Count == 0) return (Outcome.NoLanguage, "");
                string best = "";
                int bestScore = -1;
                foreach (var engine in engines)
                {
                    var result = await engine.RecognizeAsync(bitmap);
                    var text = string.Join(Environment.NewLine, result.Lines.Select(JoinWords));
                    int score = text.Count(char.IsLetterOrDigit);
                    if (score > bestScore) { bestScore = score; best = text; }
                }
                return best.Trim().Length == 0 ? (Outcome.Empty, "") : (Outcome.Ok, best.Trim());
            }
        }
        catch (Exception ex) { Storage.Log(ex); return (Outcome.Failed, ""); }
    }

    private static async Task<SoftwareBitmap> ResizeAsync(SoftwareBitmap source, int w, int h)
    {
        // Encode and decode with a transform: the supported way to scale a SoftwareBitmap.
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetSoftwareBitmap(source);
        await encoder.FlushAsync();
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var transform = new BitmapTransform { ScaledWidth = (uint)w, ScaledHeight = (uint)h, InterpolationMode = BitmapInterpolationMode.Cubic };
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
    }

    /// <summary>Windows drops spaces between some scripts; keep words apart, but not before punctuation.</summary>
    private static string JoinWords(OcrLine line)
    {
        var text = "";
        foreach (var word in line.Words)
        {
            if (text.Length > 0 && !(word.Text.Length > 0 && ".,!?:;)]}%»".Contains(word.Text[0]))) text += " ";
            text += word.Text;
        }
        return text;
    }

    private static List<OcrEngine> Engines(string preferred)
    {
        var list = new List<OcrEngine>();
        var available = OcrEngine.AvailableRecognizerLanguages.ToList();
        foreach (var tag in new[] { preferred.Split('-')[0], "en" }.Distinct())
        {
            var language = available.FirstOrDefault(l => l.LanguageTag.StartsWith(tag, StringComparison.OrdinalIgnoreCase));
            if (language is not null && OcrEngine.TryCreateFromLanguage(language) is { } engine) list.Add(engine);
        }
        if (list.Count == 0 && OcrEngine.TryCreateFromUserProfileLanguages() is { } fallback) list.Add(fallback);
        return list;
    }


    /// <summary>Reads text from BGRA pixels (for example a clipboard screenshot).</summary>
    public static async Task<(Outcome Result, string Text)> RecognizePixelsAsync(byte[] pixels, int w, int h, string preferred)
    {
        try
        {
            if (w <= 0 || h <= 0) return (Outcome.Empty, "");
            double scale = Math.Min(3, Math.Max(1, 60.0 / Math.Min(w, h)));
            scale = Math.Min(scale, OcrEngine.MaxImageDimension / (double)Math.Max(w, h));
            using var source = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
            SoftwareBitmap bitmap = source;
            if (scale > 1.05)
            {
                w = (int)(w * scale); h = (int)(h * scale);
                bitmap = await ResizeAsync(source, w, h);
            }
            using (bitmap == source ? null : bitmap)
            {
                var engines = Engines(preferred);
                if (engines.Count == 0) return (Outcome.NoLanguage, "");
                string best = "";
                int bestScore = -1;
                foreach (var engine in engines)
                {
                    var result = await engine.RecognizeAsync(bitmap);
                    var text = string.Join(Environment.NewLine, result.Lines.Select(JoinWords));
                    int score = text.Count(char.IsLetterOrDigit);
                    if (score > bestScore) { bestScore = score; best = text; }
                }
                return best.Trim().Length == 0 ? (Outcome.Empty, "") : (Outcome.Ok, best.Trim());
            }
        }
        catch (Exception ex) { Storage.Log(ex); return (Outcome.Failed, ""); }
    }
}
