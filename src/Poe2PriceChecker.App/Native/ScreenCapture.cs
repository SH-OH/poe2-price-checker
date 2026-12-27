using System.Runtime.InteropServices;
using Poe2PriceChecker.Core.Rewards;
using Drawing = System.Drawing;

namespace Poe2PriceChecker.App.Native;

/// <summary>화면에서 읽은 그림. Bgr은 한 점이 4바이트(파랑, 초록, 빨강, 안 씀)다.</summary>
internal sealed record ScreenShot(int Width, int Height, byte[] Bgr)
{
    public GrayImage ToGray() => GrayImage.FromBgr32(Width, Height, Bgr);
}

/// <summary>윈도우가 화면에 그려 둔 것을 읽는다. 게임 프로세스는 건드리지 않고, 파일로 남기지도 않는다.</summary>
internal static class ScreenCapture
{
    /// <summary>화면 좌표(픽셀)로 준 자리를 읽는다. 화면이 잠겨 있는 등 읽지 못하면 null.</summary>
    public static ScreenShot? Take(int left, int top, int width, int height)
    {
        try
        {
            using var bitmap = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var graphics = Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(left, top, 0, 0, new Drawing.Size(width, height));
            }

            var data = bitmap.LockBits(new Drawing.Rectangle(0, 0, width, height), Drawing.Imaging.ImageLockMode.ReadOnly, bitmap.PixelFormat);
            try
            {
                var pixels = new byte[width * height * 4];
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width * 4, width * 4);
                }

                return new ScreenShot(width, height, pixels);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or ExternalException)
        {
            Log.Write($"[보상] 화면을 읽지 못함: {ex.Message}");
            return null;
        }
    }
}
