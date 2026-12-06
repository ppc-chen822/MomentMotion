using System;
using System.Drawing;
using System.IO;
using System.Reflection;

// 品牌素材：图标与公众号二维码都以资源形式嵌在 exe 里，运行时从清单流读取，
// 这样分发时不需要额外带图片文件，也不会因为文件被挪走而丢图。
internal static class Brand
{
    private const string MarkResource = "MotionPhoto.Branding.Mark";
    private const string QrResource = "MotionPhoto.Branding.Qr";

    private static Image mark;
    private static Image qr;

    public static Image Mark
    {
        get
        {
            if (mark == null) mark = Load(MarkResource);
            return mark;
        }
    }

    public static Image Qr
    {
        get
        {
            if (qr == null) qr = Load(QrResource);
            return qr;
        }
    }

    private static Image Load(string name)
    {
        try
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) return null;
                using (Image source = Image.FromStream(stream))
                    return new Bitmap(source);   // Image.FromStream 依赖流生命周期，这里复制一份
            }
        }
        catch (Exception)
        {
            return null;                          // 素材缺失时界面退回矢量图标，不阻断启动
        }
    }
}
