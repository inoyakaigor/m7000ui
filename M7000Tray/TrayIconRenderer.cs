using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace M7000Tray;

/// <summary>Что рисовать внутри кольца. Приоритет: LowBattery > Envelope > Percent. Пауза — отдельный оверлей поверх любого.</summary>
public enum TrayBadge { Percent, Envelope, LowBattery }

public static partial class TrayIconRenderer
{
    /// <summary>Размер иконки трея в пикселях для текущего DPI (16 px при 100%).</summary>
    public static int IconSize => 16 * (int)GetDpiForSystem() / 96;

    // Segoe Fluent Icons есть только в Windows 11. В Windows 10 те же коды — в Segoe MDL2 Assets.
    static readonly string IconFont =
        FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static readonly Color Gold = Color.FromArgb(0xD2, 0xB0, 0x01); // как значок роуминга в окне настроек

    public static TrayBadge ChooseBadge(int? batteryPercent, int unreadSms) =>
        batteryPercent < 10 ? TrayBadge.LowBattery : unreadSms > 0 ? TrayBadge.Envelope : TrayBadge.Percent;

    /// <summary>Цвет остатка трафика. light — светлый фон (панель задач или окно): тёмные варианты тех же оттенков,
    /// яркие жёлтый и голубой на светлом почти не видны.</summary>
    public static Color ColorFor(double percent, bool light = false) => (percent, light) switch
    {
        ( >= 90, false) => Color.FromArgb(0x00, 0xBF, 0xFF), // небесно-голубой
        ( >= 90, true) => Color.FromArgb(0x00, 0x7F, 0xC4),
        ( >= 40, false) => Color.FromArgb(0x2E, 0xCC, 0x40), // зелёный
        ( >= 40, true) => Color.FromArgb(0x1E, 0x8E, 0x2C),
        ( >= 10, false) => Color.FromArgb(0xFF, 0xD7, 0x00), // жёлтый
        ( >= 10, true) => Color.FromArgb(0xC2, 0x8C, 0x00),
        (_, false) => Color.FromArgb(0xFF, 0x3B, 0x30),      // красный
        (_, true) => Color.FromArgb(0xD0, 0x24, 0x1C),
    };

    /// <summary>percent = остаток трафика 0..100; null — данных ещё нет, идёт загрузка (серое кольцо и «?»).</summary>
    public static Icon Render(double? percent, TrayBadge badge = TrayBadge.Percent, int batteryPercent = 0, bool charging = false, bool paused = false)
    {
        int size = IconSize;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            float stroke = Math.Max(1.5f, size / 10f);
            var rect = new RectangleF(stroke / 2, stroke / 2, size - stroke, size - stroke);
            if (percent is { } p)
            {
                using var pen = new Pen(ColorFor(p, IsTaskbarLight()), stroke);
                float sweep = (float)(Math.Clamp(p, 0, 100) * 3.6);
                if (sweep > 0) g.DrawArc(pen, rect, -90, sweep); // от 12 часов по часовой
            }
            else
            {
                using var pen = new Pen(Color.Gray, stroke);
                g.DrawEllipse(pen, rect);
            }

            string text; string fontName; FontStyle style; float fontPx; Color color;
            switch (badge)
            {
                case TrayBadge.LowBattery:
                    (text, fontName, style, fontPx, color) = (Glyphs.Battery(batteryPercent, charging), IconFont, FontStyle.Regular, size * 0.62f, ColorFor(0, IsTaskbarLight()));
                    break;
                case TrayBadge.Envelope:
                    (text, fontName, style, fontPx, color) = ("\uE715", IconFont, FontStyle.Regular, size * 0.6f, Gold); // закрытый конверт
                    break;
                default:
                    text = percent is { } v ? ((int)Math.Floor(Math.Clamp(v, 0, 100))).ToString() : "?";
                    bool three = text.Length >= 3;
                    (fontName, style, fontPx) = ("Segoe UI Semibold", FontStyle.Regular, size * (three ? 0.46f : 0.62f)); // Bold в трее слишком жирный
                    color = IsTaskbarLight() ? Color.Black : Color.White;
                    break;
            }
            using var family = new FontFamily(fontName);
            using var brush = new SolidBrush(color);

            // Центрируем по реальным контурам, а не по метрикам строки (там запас под выносные элементы — цифры уезжали).
            using var path = new GraphicsPath();
            path.AddString(text, family, (int)style, fontPx, PointF.Empty, StringFormat.GenericTypographic);
            var b = path.GetBounds();
            using var shift = new Matrix();
            shift.Translate(size / 2f - (b.X + b.Width / 2), size / 2f - (b.Y + b.Height / 2));
            path.Transform(shift);
            g.FillPath(brush, path);
            // Глифы Fluent — тонкий контур, в 16–32 px он бледнеет. Обводим тем же цветом для толщины.
            if (badge is TrayBadge.Envelope or TrayBadge.LowBattery)
            {
                using var pen = new Pen(color, Math.Max(1f, size / 20f)) { LineJoin = LineJoin.Round };
                g.DrawPath(pen, path);
            }

            if (paused) DrawPauseOverlay(g, size); // поверх любого значка
        }

        // Icon.FromHandle не владеет HICON: клонируем в самостоятельную иконку и сразу освобождаем исходный.
        IntPtr h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    /// <summary>F175 — оверлей-пауза из Segoe Fluent Icons: в клетке шрифта сидит в правом нижнем углу.
    /// Шрифт в 1,5 раза больше иконки, иначе пауза в трее — пара пикселей; подложка — чёрная, альфа 50%.</summary>
    static void DrawPauseOverlay(Graphics g, int size)
    {
        using var family = new FontFamily(IconFont);
        using var path = new GraphicsPath();
        path.AddString("\uF175", family, (int)FontStyle.Regular, size * 1.5f, PointF.Empty, StringFormat.GenericTypographic);
        var b = path.GetBounds();
        float inset = size * 0.1f;
        using var shift = new Matrix();
        shift.Translate(size - inset - b.Right, size - inset - b.Bottom); // прижать к правому нижнему углу
        path.Transform(shift);
        b = path.GetBounds();

        float padX = b.Width * 0.45f, padY = b.Height * 0.3f;
        using var back = new SolidBrush(Color.FromArgb(128, 0, 0, 0));
        g.FillEllipse(back, b.X - padX, b.Y - padY, b.Width + 2 * padX, b.Height + 2 * padY);
        using var brush = new SolidBrush(Color.White);
        g.FillPath(brush, path);
    }

    public static bool IsAppsLight() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 1;

    static bool IsTaskbarLight() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);
}
