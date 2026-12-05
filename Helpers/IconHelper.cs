using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ProxiGUI.Helpers;

public static class IconHelper
{
    private static string CacheDirectory =>
        Path.Combine(AppContext.BaseDirectory, "cache");

    /// <summary>Достаёт ассоциированную иконку .exe и возвращает замороженный ImageSource (null при неудаче).</summary>
    public static ImageSource? FromFile(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            var source = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Иконка приложения с кэшем в ./cache: сначала ищем сохранённый PNG,
    /// и только если его нет — извлекаем из exe и кладём в кэш.
    /// Благодаря этому карточка показывает иконку, даже когда программа закрыта
    /// или exe временно недоступен.
    /// </summary>
    public static ImageSource? GetAppIcon(string exePath)
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            var key = Convert.ToHexString(
                SHA1.HashData(Encoding.UTF8.GetBytes(exePath.ToLowerInvariant())))[..16];
            var cacheFile = Path.Combine(CacheDirectory, key + ".png");

            if (File.Exists(cacheFile))
            {
                var cached = new BitmapImage();
                cached.BeginInit();
                cached.CacheOption = BitmapCacheOption.OnLoad;
                cached.UriSource = new Uri(cacheFile, UriKind.Absolute);
                cached.EndInit();
                cached.Freeze();
                return cached;
            }

            var source = FromFile(exePath);
            if (source is BitmapSource bitmap)
            {
                try
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var fs = File.Create(cacheFile);
                    encoder.Save(fs);
                }
                catch { /* не смогли закэшировать — не страшно */ }
            }
            return source;
        }
        catch
        {
            return FromFile(exePath);
        }
    }

    /// <summary>Стандартная иконка папки Windows (через SHGetStockIconInfo).</summary>
    public static ImageSource? GetFolderIcon()
    {
        try
        {
            var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
            // SIID_FOLDER = 3, SHGSI_ICON | SHGSI_LARGEICON
            if (SHGetStockIconInfo(3, 0x100 | 0x0, ref info) != 0 || info.hIcon == IntPtr.Zero)
                return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(
                    info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                DestroyIcon(info.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szPath;
    }

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
