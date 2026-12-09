using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace TNYERP.Pages
{
    /// <summary>关于页：版本、简介与赞助说明的占位入口。</summary>
    public sealed partial class AboutPage : Page
    {
        public AboutPage()
        {
            InitializeComponent();
            VersionBadgeText.Text = Services.AppVersion.Display;
            VersionLineText.Text = "当前版本：" + Services.AppVersion.Display;
            _ = LoadQrImagesAsync();
        }

        /// <summary>
        /// 收款码作为程序集内置资源（EmbeddedResource）加载，不读磁盘上的 Assets 文件。
        /// 用户即使替换输出目录里的同名图片，也不会影响这里显示的内容。
        /// </summary>
        private async Task LoadQrImagesAsync()
        {
            try
            {
                AlipayQrImage.Source = await LoadEmbeddedBitmapAsync("AlipayQR.png");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("AlipayQR 加载失败：" + ex.Message);
            }
            try
            {
                WeChatQrImage.Source = await LoadEmbeddedBitmapAsync("WeChatQR.png");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("WeChatQR 加载失败：" + ex.Message);
            }
        }

        private static async Task<BitmapImage> LoadEmbeddedBitmapAsync(string fileSuffix)
        {
            Assembly asm = typeof(AboutPage).Assembly;
            // 资源全名形如 TNYERP.Assets.AlipayQR.png，用后缀匹配避免命名空间变动导致找不到
            string name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(fileSuffix, StringComparison.OrdinalIgnoreCase));
            if (name == null) return null;

            using Stream stream = asm.GetManifestResourceStream(name);
            if (stream == null) return null;

            using MemoryStream ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;

            BitmapImage bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(ms.AsRandomAccessStream());
            return bitmap;
        }
    }
}
