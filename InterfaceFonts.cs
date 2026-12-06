using System;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;

internal static class InterfaceFonts
{
    private static readonly PrivateFontCollection Regular = Load("MotionPhoto.Fonts.Regular");
    private static readonly PrivateFontCollection Medium = Load("MotionPhoto.Fonts.Medium");

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr AddFontMemResourceEx(IntPtr data, uint length, IntPtr reserved, out uint fontCount);

    public static Font Create(float size, bool medium = false)
    {
        // Each face is a separate legacy Windows family and uses FontStyle.Regular.
        using (FontFamily family = (medium ? Medium : Regular).Families[0])
            return new Font(family, size, FontStyle.Regular);
    }

    private static PrivateFontCollection Load(string resource)
    {
        byte[] data;
        using (Stream input = typeof(InterfaceFonts).Assembly.GetManifestResourceStream(resource))
        {
            if (input == null)
                throw new InvalidOperationException("程序缺少内置字体资源。");
            using (var reader = new BinaryReader(input))
                data = reader.ReadBytes(checked((int)input.Length));
        }

        // GDI+ requires the memory to stay valid for the lifetime of the collection.
        // WinForms' native controls and TextRenderer also use the process-private GDI registration.
        var memory = GCHandle.Alloc(data, GCHandleType.Pinned);
        IntPtr address = memory.AddrOfPinnedObject();
        var collection = new PrivateFontCollection();
        try
        {
            collection.AddMemoryFont(address, data.Length);
            uint fontCount;
            if (AddFontMemResourceEx(address, (uint)data.Length, IntPtr.Zero, out fontCount) == IntPtr.Zero || fontCount == 0)
                throw new InvalidOperationException("无法加载内置字体。");
            return collection;
        }
        catch
        {
            collection.Dispose();
            memory.Free();
            throw;
        }
    }
}
