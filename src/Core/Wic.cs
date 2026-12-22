using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace FastClip;

/// <summary>Системные кодеки Windows (WIC): PNG и JPEG. Вызывать только из фоновых потоков.</summary>
public static class Wic
{
    static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op) => op.AsTask().GetAwaiter().GetResult();

    static InMemoryRandomAccessStream Stream(byte[] data)
    {
        var s = new InMemoryRandomAccessStream();
        s.WriteAsync(data.AsBuffer()).AsTask().GetAwaiter().GetResult();
        s.Seek(0);
        return s;
    }

    /// <summary>null: не картинка или данные повреждены.</summary>
    public static Pixels? Decode(byte[] data)
    {
        try
        {
            using var s = Stream(data);
            var dec = Wait(BitmapDecoder.CreateAsync(s));
            if ((long)dec.PixelWidth * dec.PixelHeight > 500_000_000) return null;
            var pd = Wait(dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage));
            var px = pd.DetachPixelData();
            bool alpha = false;
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 255) { alpha = true; break; }
            return new((int)dec.PixelWidth, (int)dec.PixelHeight, px, alpha);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    public static byte[] Encode(Pixels p, bool jpeg, double quality = 0.82)
    {
        using var s = new InMemoryRandomAccessStream();
        BitmapEncoder enc;
        if (jpeg)
        {
            var o = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue((float)quality, Windows.Foundation.PropertyType.Single) } };
            enc = Wait(BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, s, o));
        }
        else enc = Wait(BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, s));
        enc.SetPixelData(BitmapPixelFormat.Bgra8, jpeg ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Straight, (uint)p.Width, (uint)p.Height, 96, 96, p.Bgra);
        enc.FlushAsync().AsTask().GetAwaiter().GetResult();
        var r = new byte[s.Size];
        s.Seek(0);
        s.ReadAsync(r.AsBuffer(), (uint)r.Length, InputStreamOptions.None).AsTask().GetAwaiter().GetResult();
        return r;
    }
}
