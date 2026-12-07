using System.Numerics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Vela.Player;

/// <summary>
/// 拖动预览帧的 CPU VR 转平面反投影（移植自 Apple <c>VRPreviewFlattener</c>，与 <c>vr_flatten.glsl</c> 同公式）：
/// 对同一分辨率与视角缓存采样 LUT（最多保留 2 组）并使用定点双线性插值，
/// 在毫秒内把 480p 左右/上下/鱼眼预览图展平为与主画面视角一致的 2D 预览图。
/// </summary>
public static class VRPreviewFlattener
{
    private readonly record struct MapKey(int SrcWidth, int SrcHeight, int OutWidth, int OutHeight, VRLayout Layout, VRViewState View);
    private readonly record struct Sample(int I00, int I10, int I01, int I11, ushort Wx, ushort Wy);

    private static readonly Lock CacheGate = new();
    private static readonly List<(MapKey Key, Sample[] Samples)> LutCache = [];

    /// <summary>将 BGRA8 像素缓冲按 VR 排布与当前视角反投影到目标尺寸（BGRA8）。</summary>
    public static byte[] FlattenBgra(byte[] source, int srcWidth, int srcHeight, VRLayout layout, VRViewState view, int outWidth = 480, int outHeight = 270)
    {
        if (srcWidth <= 1 || srcHeight <= 1 || outWidth <= 0 || outHeight <= 0 || source.Length < srcWidth * srcHeight * 4)
            return source;

        var key = new MapKey(srcWidth, srcHeight, outWidth, outHeight, layout, view);
        var samples = LookupLut(key);
        var output = new byte[outWidth * outHeight * 4];
        var total = outWidth * outHeight;

        for (var index = 0; index < total; index++)
        {
            var sample = samples[index];
            var target = index * 4;
            output[target + 3] = 255;
            var i00 = sample.I00;
            if (i00 < 0) continue;

            var i10 = sample.I10;
            var i01 = sample.I01;
            var i11 = sample.I11;
            int wx = sample.Wx;
            int wy = sample.Wy;
            var invWx = 256 - wx;
            var invWy = 256 - wy;
            var w00 = invWx * invWy;
            var w10 = wx * invWy;
            var w01 = invWx * wy;
            var w11 = wx * wy;

            for (var channel = 0; channel < 3; channel++)
            {
                var sum = source[i00 + channel] * w00
                    + source[i10 + channel] * w10
                    + source[i01 + channel] * w01
                    + source[i11 + channel] * w11;
                output[target + channel] = (byte)((sum + 32768) >> 16);
            }
        }
        return output;
    }

    /// <summary>读取 JPEG/PNG 预览帧文件，反投影展平后写入目标 JPEG 文件。</summary>
    public static async Task<bool> FlattenFileAsync(
        string sourcePath, string destPath, VRLayout layout, VRViewState view, int outWidth = 480, int outHeight = 270)
    {
        try
        {
            var raw = await File.ReadAllBytesAsync(sourcePath).ConfigureAwait(false);
            return await FlattenBytesToFileAsync(raw, destPath, layout, view, outWidth, outHeight).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    /// <summary>将内存中的 JPEG/PNG 字节反投影展平并写入目标 JPEG 文件。</summary>
    public static async Task<bool> FlattenBytesToFileAsync(
        byte[] imageBytes, string destPath, VRLayout layout, VRViewState view, int outWidth = 480, int outHeight = 270)
    {
        try
        {
            using var input = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(input.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(imageBytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            input.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(input);
            var srcWidth = (int)decoder.PixelWidth;
            var srcHeight = (int)decoder.PixelHeight;
            if (srcWidth <= 1 || srcHeight <= 1) return false;

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var srcBytes = pixelData.DetachPixelData();
            var flatBytes = FlattenBgra(srcBytes, srcWidth, srcHeight, layout, view, outWidth, outHeight);

            using var output = new InMemoryRandomAccessStream();
            var propertySet = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(0.75f, Windows.Foundation.PropertyType.Single)
            };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, propertySet);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)outWidth, (uint)outHeight, 96, 96, flatBytes);
            await encoder.FlushAsync();

            output.Seek(0);
            var encoded = new byte[output.Size];
            using (var reader = new DataReader(output.GetInputStreamAt(0)))
            {
                await reader.LoadAsync((uint)encoded.Length);
                reader.ReadBytes(encoded);
            }
            await File.WriteAllBytesAsync(destPath, encoded).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private static Sample[] LookupLut(MapKey key)
    {
        lock (CacheGate)
        {
            foreach (var entry in LutCache)
            {
                if (entry.Key == key) return entry.Samples;
            }
        }
        var built = BuildLut(key);
        lock (CacheGate)
        {
            LutCache.RemoveAll(entry => entry.Key == key);
            LutCache.Add((key, built));
            if (LutCache.Count > 2) LutCache.RemoveAt(0);
        }
        return built;
    }

    private static Sample[] BuildLut(MapKey key)
    {
        var srcWidth = key.SrcWidth;
        var srcHeight = key.SrcHeight;
        var outWidth = key.OutWidth;
        var outHeight = key.OutHeight;
        var aspect = (double)outWidth / outHeight;
        var tanHalf = Math.Tan(Radians(key.View.OutputFov) * 0.5) / Math.Max(aspect, 1.0);
        var sx = aspect * tanHalf;
        var sy = tanHalf;

        var yaw = Radians(key.View.Yaw);
        var pitch = Radians(key.View.Pitch);
        var cy = Math.Cos(yaw);
        var syYaw = Math.Sin(yaw);
        var cp = Math.Cos(pitch);
        var sp = Math.Sin(pitch);

        var col0 = new Vector3((float)(sx * cy), 0, (float)(-sx * syYaw));
        var col1 = new Vector3((float)(-sy * sp * syYaw), (float)(sy * cp), (float)(-sy * sp * cy));
        var col2 = new Vector3((float)(cp * syYaw), (float)sp, (float)(cp * cy));

        var sourceFov = key.Layout.Projection == VRProjectionKind.Equirect ? 360.0 : Math.Max(key.Layout.InputFov, 1.0);
        var invSourceFovRad = 1.0 / Radians(sourceFov);
        var invPi = 1.0 / Math.PI;
        var uvScaleX = key.Layout.Stereo == VRStereo.SideBySide ? 0.5 : 1.0;
        var uvScaleY = key.Layout.Stereo == VRStereo.TopBottom ? 0.5 : 1.0;

        var maxX = srcWidth - 1.0;
        var maxY = srcHeight - 1.0;
        var samples = new Sample[outWidth * outHeight];
        var cursor = 0;

        for (var y = 0; y < outHeight; y++)
        {
            var ndcY = (float)(1.0 - (y + 0.5) / outHeight * 2.0);
            var rowBase = col1 * ndcY + col2;
            for (var x = 0; x < outWidth; x++)
            {
                var ndcX = (float)((x + 0.5) / outWidth * 2.0 - 1.0);
                var look = Vector3.Normalize(col0 * ndcX + rowBase);

                double u, v;
                var inBounds = true;
                if (key.Layout.Projection == VRProjectionKind.Fisheye)
                {
                    var theta = Math.Acos(Math.Clamp(look.Z, -1.0, 1.0));
                    var r = theta * invSourceFovRad;
                    if (r > 0.5)
                    {
                        inBounds = false;
                        u = v = -1;
                    }
                    else
                    {
                        var mag = double.Hypot(look.X, look.Y);
                        if (mag > 1e-6)
                        {
                            u = (look.X / mag) * r + 0.5;
                            v = 1.0 - ((look.Y / mag) * r + 0.5);
                        }
                        else
                        {
                            u = v = 0.5;
                        }
                    }
                }
                else
                {
                    var lon = Math.Atan2(look.X, look.Z);
                    var lat = Math.Asin(Math.Clamp(look.Y, -1.0, 1.0));
                    u = lon * invSourceFovRad + 0.5;
                    v = 0.5 - lat * invPi;
                }

                if (!inBounds || u < 0 || u > 1 || v < 0 || v > 1)
                {
                    samples[cursor++] = new Sample(-1, 0, 0, 0, 0, 0);
                    continue;
                }

                var fx = u * uvScaleX * maxX;
                var fy = v * uvScaleY * maxY;
                var x0 = (int)fx;
                var y0 = (int)fy;
                var x1 = Math.Min(x0 + 1, srcWidth - 1);
                var y1 = Math.Min(y0 + 1, srcHeight - 1);
                var wx = (ushort)Math.Round((fx - x0) * 256.0);
                var wy = (ushort)Math.Round((fy - y0) * 256.0);
                var row0 = y0 * srcWidth;
                var row1 = y1 * srcWidth;
                samples[cursor++] = new Sample(
                    (row0 + x0) * 4,
                    (row0 + x1) * 4,
                    (row1 + x0) * 4,
                    (row1 + x1) * 4,
                    wx,
                    wy);
            }
        }
        return samples;
    }

    private static double Radians(double degrees) => degrees * (Math.PI / 180.0);
}
