using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Mousey;

/// <summary>用 DirectWrite 写字，和任务栏时钟是同一个引擎。GDI+ 写的小字笔画发灰，摆在时钟旁边显得糊。只在界面线程用。</summary>
static unsafe class SystemText
{
    const int Margin = 2; // 笔画可能比字宽多出一点
    static readonly nint writer = CreateWriter(), target = CreateTarget();

    public static float Width(string text, string font, float size)
    {
        nint layout = Layout(text, font, size);
        try { return Measure(layout).Width; }
        finally { Marshal.Release(layout); }
    }

    /// <summary>从 x 开始写，上下以 middle 居中。</summary>
    public static void Draw(Graphics g, string text, string font, float size, Color color, float x, float middle)
    {
        nint layout = Layout(text, font, size);
        try
        {
            var m = Measure(layout);
            int left = (int)MathF.Floor(x), width = (int)MathF.Ceiling(m.Width) + 2 * Margin + 1, height = (int)MathF.Ceiling(m.Height) + 1;
            var at = new Rectangle(left - Margin, (int)MathF.Round(middle - m.Height / 2), width, height); // 上下对齐整像素，横线才不糊
            Paint(layout, x - left + Margin, color, width, height, image => g.DrawImage(image, at));
        }
        finally { Marshal.Release(layout); }
    }

    static Metrics Measure(nint layout)
    {
        Metrics result;
        Check(((delegate* unmanaged<nint, Metrics*, int>)Method(layout, 60))(layout, &result)); // GetMetrics
        return result;
    }

    static void Paint(nint layout, float x, Color color, int width, int height, Action<Bitmap> use)
    {
        var header = new Header { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        nint dc = CreateCompatibleDC(0), bitmap = CreateDIBSection(0, ref header, 0, out nint bits, 0, 0), old = SelectObject(dc, bitmap), brush = 0;
        try
        {
            var area = new Rect { Right = width, Bottom = height };
            Check(((delegate* unmanaged<nint, nint, Rect*, int>)Method(target, 57))(target, dc, &area)); // BindDC
            var rgba = stackalloc float[] { color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f };
            Check(((delegate* unmanaged<nint, float*, nint, nint*, int>)Method(target, 8))(target, rgba, 0, &brush)); // CreateSolidColorBrush
            ((delegate* unmanaged<nint, void>)Method(target, 48))(target); // BeginDraw
            ((delegate* unmanaged<nint, int, void>)Method(target, 34))(target, 2); // SetTextAntialiasMode：灰度，底是透明的用不了 ClearType
            ((delegate* unmanaged<nint, PointF, nint, nint, int, void>)Method(target, 28))(target, new PointF(x, 0), layout, brush, 0); // DrawTextLayout
            Check(((delegate* unmanaged<nint, nint, nint, int>)Method(target, 49))(target, 0, 0)); // EndDraw
            GdiFlush();
            using var image = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
            use(image);
        }
        finally { if (brush != 0) Marshal.Release(brush); SelectObject(dc, old); DeleteObject(bitmap); DeleteDC(dc); }
    }

    static nint Layout(string text, string font, float size)
    {
        nint format, layout;
        fixed (char* name = font, locale = "zh-cn", chars = text)
        {
            Check(((delegate* unmanaged<nint, char*, nint, int, int, int, float, char*, nint*, int>)Method(writer, 15))(writer, name, 0, 400, 0, 5, size, locale, &format)); // CreateTextFormat
            try { Check(((delegate* unmanaged<nint, char*, int, nint, float, float, nint*, int>)Method(writer, 18))(writer, chars, text.Length, format, 10000, 10000, &layout)); } // CreateTextLayout
            finally { Marshal.Release(format); }
        }
        return layout;
    }

    static nint CreateWriter()
    {
        Check(DWriteCreateFactory(0, new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), out nint factory));
        return factory;
    }

    static nint CreateTarget()
    {
        Check(D2D1CreateFactory(0, new Guid("06152247-6f50-465a-9245-118bfd3b6007"), 0, out nint factory));
        var options = new Options { Type = 1, Format = 87, Alpha = 1, DpiX = 96, DpiY = 96 }; // 软件绘制：字很少，也不用管显卡重置；BGRA，预乘透明度
        nint result;
        Check(((delegate* unmanaged<nint, Options*, nint*, int>)Method(factory, 16))(factory, &options, &result)); // CreateDCRenderTarget
        return result;
    }

    // 这两套接口 .NET 没有现成的封装，按头文件里的顺序号直接调
    static nint Method(nint instance, int index) => (*(nint**)instance)[index];
    static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Options { public int Type, Format, Alpha; public float DpiX, DpiY; public int Usage, MinLevel; }
    [StructLayout(LayoutKind.Sequential)] struct Metrics { public float Left, Top, Width, WidthWithSpaces, Height, LayoutWidth, LayoutHeight; public int BidiDepth, Lines; }
    [StructLayout(LayoutKind.Sequential)] struct Header { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, XPerMeter, YPerMeter, Used, Important; }
    [DllImport("d2d1.dll")] static extern int D2D1CreateFactory(int type, in Guid id, nint options, out nint factory);
    [DllImport("dwrite.dll")] static extern int DWriteCreateFactory(int type, in Guid id, out nint factory);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref Header header, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
}
