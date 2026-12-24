using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace M7000Tray;

public sealed class Settings
{
    // Пароль хранится зашифрованным DPAPI (привязан к пользователю Windows).
    public string? PasswordProtected { get; set; }
    public double LimitGb { get; set; } = 50;
    // receivedTime самой новой SMS, о которой уже знаем ("yyyy-MM-dd HH:mm:ss").
    public string? LastSmsTime { get; set; }
    public bool AutoStart { get; set; } = true;
    // Израсходовано из текущего пакета. Копится приложением из приращений счётчика роутера,
    // потому что пакет живёт по своему графику, а счётчик роутера обнуляется в день оплаты.
    public double UsedBytes { get; set; }
    // Последнее увиденное значение totalStatistics роутера — база для следующего приращения.
    public double? LastRouterTotal { get; set; }
    // MAC нашего роутера из ARP (без разделителей, заглавными). Запоминается при первом успешном опросе;
    // в сети, где у 192.168.0.1 другой MAC, приложение не логинится.
    public string? RouterMac { get; set; }
    // Пользователь сменил пароль или сказал, что роутер новый: следующий опрос примет любой MAC. В файл не пишется.
    public bool AcceptNewRouter { get; set; }

    public const double BytesPerGb = 1024d * 1024 * 1024; // роутер считает в ГиБ

    /// <summary>Сколько байт ушло с прошлого опроса. Счётчик роутера уменьшился — значит, он обнулился, и всё текущее — новое.</summary>
    public static double RouterDelta(double? last, double current) =>
        last is not { } l ? 0 : current >= l ? current - l : current;

    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Igor Zviagintsev", "M7000");
    static readonly string FilePath = Path.Combine(Dir, "settings.ini");

    // Время записи файла, который отражает этот объект. Новее — значит, ini поправили руками.
    DateTime _fileTime;

    public string Password
    {
        get => PasswordProtected is null ? "" :
            Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(PasswordProtected), null, DataProtectionScope.CurrentUser));
        set => PasswordProtected = string.IsNullOrEmpty(value) ? null :
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    /// <summary>Приводит HKCU\...\Run в соответствие с AutoStart. Путь переписывается каждый раз — exe могли переместить.</summary>
    public void ApplyAutoStart()
    {
        using var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (AutoStart) run.SetValue("M7000", $"\"{Environment.ProcessPath}\"");
        else run.DeleteValue("M7000", throwOnMissingValue: false);
    }

    /// <summary>Пишет необработанное исключение в crash.log рядом с settings.ini — у tray-приложения нет консоли.</summary>
    public static void LogCrash(object error)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "crash.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {error}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    public static Settings Load()
    {
        var s = new Settings();
        if (File.Exists(FilePath)) s.ReadFile();
        return s;
    }

    void ReadFile()
    {
        var time = File.GetLastWriteTimeUtc(FilePath);
        Apply(File.ReadAllLines(FilePath));
        _fileTime = time;
    }

    /// <summary>Плоский ini: key=value, секции и комментарии (; #) игнорируются. Непонятное значение не сбрасывает настройку —
    /// остаётся прежнее, а в crash.log появляется запись.</summary>
    internal void Apply(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            int eq = line.IndexOf('=');
            if (eq <= 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim();
            switch (key)
            {
                case nameof(PasswordProtected): PasswordProtected = value.Length > 0 ? value : null; break;
                case nameof(LimitGb) when ParseNumber(value) is > 0 and var gb: LimitGb = gb; break;
                case nameof(LastSmsTime): LastSmsTime = value.Length > 0 ? value : null; break;
                case nameof(AutoStart) when bool.TryParse(value, out var on): AutoStart = on; break;
                case nameof(UsedBytes) when ParseNumber(value) is { } used: UsedBytes = used; break;
                case nameof(RouterMac) when value.Length == 0: RouterMac = null; break;
                case nameof(RouterMac) when RouterClient.NormalizeMac(value) is { Length: 12 } mac: RouterMac = mac; break;
                case nameof(LastRouterTotal) when value.Length == 0: LastRouterTotal = null; break;
                case nameof(LastRouterTotal) when ParseNumber(value) is { } total: LastRouterTotal = total; break;
                case nameof(LimitGb) or nameof(AutoStart) or nameof(UsedBytes) or nameof(RouterMac) or nameof(LastRouterTotal):
                    LogCrash($"settings.ini: непонятное значение {key}={value}, оставлено прежнее");
                    break;
            }
        }
    }

    /// <summary>Число, как его пишут руками: «25.5», «25,5», «5 000 000». null — не число.</summary>
    internal static double? ParseNumber(string value)
    {
        string s = string.Concat(value.Where(c => !char.IsWhiteSpace(c))).Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    }

    /// <summary>Перечитывает ini, если его изменили снаружи. Объект остаётся тем же — на него ссылаются App и окно.</summary>
    public bool ReloadIfChanged()
    {
        if (!File.Exists(FilePath) || File.GetLastWriteTimeUtc(FilePath) == _fileTime) return false;
        ReadFile();
        return true;
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllLines(FilePath,
        [
            "[M7000]",
            $"{nameof(PasswordProtected)}={PasswordProtected}",
            $"{nameof(LimitGb)}={LimitGb.ToString(CultureInfo.InvariantCulture)}",
            $"{nameof(LastSmsTime)}={LastSmsTime}",
            $"{nameof(AutoStart)}={AutoStart}",
            $"{nameof(UsedBytes)}={UsedBytes.ToString("R", CultureInfo.InvariantCulture)}",
            $"{nameof(LastRouterTotal)}={LastRouterTotal?.ToString("R", CultureInfo.InvariantCulture)}",
            $"{nameof(RouterMac)}={RouterMac}",
        ]);
        _fileTime = File.GetLastWriteTimeUtc(FilePath);
    }
}
