using Net.Codecrete.QrCodeGenerator;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace Toolbox.Web.Tests;

/// <summary>Liest einen QR-Code mit ZXing, also mit anderem Code als dem, der ihn schreibt.</summary>
internal static class QrReader
{
    private const int Border = 4;
    private const int Scale = 4;

    public static string Read(QrCode code)
    {
        var width = (code.Size + 2 * Border) * Scale;
        var pixels = new byte[width * width];
        for (var y = 0; y < width; y++)
        {
            for (var x = 0; x < width; x++)
                pixels[y * width + x] = code.GetModule(x / Scale - Border, y / Scale - Border) ? (byte)0 : (byte)255;
        }
        var source = new RGBLuminanceSource(pixels, width, width, RGBLuminanceSource.BitmapFormat.Gray8);
        return new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(source)))?.Text ?? "(nicht lesbar)";
    }
}
