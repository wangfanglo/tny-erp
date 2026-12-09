using System;
using System.Drawing;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace TNYERP.Services
{
    /// <summary>
    /// 订单二维码：内容就是工单号，扫码枪/手机扫出来可直接粘进工单搜索框。
    /// 不依赖 ZXing 的 Bitmap renderer，按 BitMatrix 自己画，避免额外的 System.Drawing 绑定包。
    /// </summary>
    public static class OrderQr
    {
        public static Bitmap Render(string text, int size = 72)
        {
            var writer = new QRCodeWriter();
            BitMatrix matrix = writer.encode(text ?? string.Empty, BarcodeFormat.QR_CODE, size, size);

            var bmp = new Bitmap(matrix.Width, matrix.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                using var black = new SolidBrush(Color.Black);
                for (int y = 0; y < matrix.Height; y++)
                {
                    for (int x = 0; x < matrix.Width; x++)
                    {
                        if (matrix[x, y]) g.FillRectangle(black, x, y, 1, 1);
                    }
                }
            }
            return bmp;
        }
    }
}
