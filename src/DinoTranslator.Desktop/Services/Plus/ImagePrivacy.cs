using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DinoTranslator.Desktop.Services.Plus;

/// <summary>
/// Antes de mandar uma foto: grava de novo só os pixels, sem os metadados (local do GPS, modelo do
/// celular, data, miniatura original) e já na posição certa; fotos enormes ficam com no máximo
/// 2560 px no lado maior. Só JPEG e PNG; os outros formatos vão como estão.
/// </summary>
public static class ImagePrivacy
{
    public const int MaxSide = 2560;

    /// <summary>A foto limpa, ou null quando não é JPEG/PNG ou não dá para ler (vai como está).</summary>
    public static byte[]? Clean(byte[] original)
    {
        var jpeg = original.Length > 3 && original[0] == 0xFF && original[1] == 0xD8 && original[2] == 0xFF;
        var png = original.Length > 8 && original.AsSpan(0, 8).SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        if (!jpeg && !png)
        {
            return null;
        }
        try
        {
            using var input = new MemoryStream(original, writable: false);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapSource image = decoder.Frames[0];
            var orientation = Orientation(decoder.Frames[0].Metadata as BitmapMetadata);

            var transforms = new TransformGroup();
            var scale = Math.Min(1.0, MaxSide / (double)Math.Max(image.PixelWidth, image.PixelHeight));
            if (scale < 1)
            {
                transforms.Children.Add(new ScaleTransform(scale, scale));
            }
            // EXIF: 2 espelho, 3 180°, 4 espelho vertical, 5 90°+espelho, 6 90°, 7 270°+espelho, 8 270°.
            if (orientation is 5 or 6)
            {
                transforms.Children.Add(new RotateTransform(90));
            }
            else if (orientation is 7 or 8)
            {
                transforms.Children.Add(new RotateTransform(270));
            }
            else if (orientation == 3)
            {
                transforms.Children.Add(new RotateTransform(180));
            }
            if (orientation is 2 or 5 or 7)
            {
                transforms.Children.Add(new ScaleTransform(-1, 1));
            }
            else if (orientation == 4)
            {
                transforms.Children.Add(new ScaleTransform(1, -1));
            }
            if (transforms.Children.Count > 0)
            {
                image = new TransformedBitmap(image, transforms);
            }

            BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 88 } : new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static int Orientation(BitmapMetadata? metadata)
    {
        try
        {
            return metadata?.GetQuery("System.Photo.Orientation") is ushort value and >= 1 and <= 8 ? value : 1;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return 1;
        }
    }
}
