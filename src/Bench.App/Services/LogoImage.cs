using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Bench.App.Services;

/// <summary>Turns any picture into a small PNG that fits into every report.</summary>
public static class LogoImage
{
    /// <summary>Twice the size on paper, so that it stays sharp when printed.</summary>
    private const double MaxWidth = 480, MaxHeight = 160;

    /// <returns>Null when the file is no picture that Windows can read.</returns>
    public static byte[]? Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            BitmapSource image = BitmapDecoder.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var scale = Math.Min(MaxWidth / image.PixelWidth, MaxHeight / image.PixelHeight);
            if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0)));
            using var png = new MemoryStream();
            encoder.Save(png);
            return png.ToArray();
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or FormatException or ArgumentException or OverflowException or COMException)
        {
            return null;
        }
    }

    public static ImageSource? Show(byte[]? png)
    {
        if (png is null) return null;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
