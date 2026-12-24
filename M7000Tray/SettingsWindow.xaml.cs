using System.Globalization;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace M7000Tray;

public sealed partial class SettingsWindow : Window
{
    readonly Settings _settings;
    readonly Action<bool> _onSaved;
    readonly Action _onNewRouter;
    // Что окно само подставило в поля. Отличается от введённого — значит, пользователь правил, и опрос поле не трогает.
    double _shownLimit, _shownRemaining;

    // Версия из сборки: <Version> в M7000Tray.csproj = дата и время сборки (yy.M.d.HHmm).
    public string AppVersion { get; } = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "";
    // Последнее состояние от App — показывается, когда поля не редактируются.
    string _status = "";
    double? _percentLeft;
    bool _error;

    public SettingsWindow(Settings settings, Action<bool> onSaved, Action onNewRouter)
    {
        InitializeComponent();
        _settings = settings;
        _onSaved = onSaved;
        _onNewRouter = onNewRouter;

        PasswordInput.Password = settings.Password;
        LimitInput.Value = _shownLimit = settings.LimitGb;
        RemainingInput.Value = _shownRemaining = CurrentRemainingGb();
        AutoStartInput.IsOn = settings.AutoStart;

        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "M7000.ico"));

        // Небольшое окно без ресайза, в правом нижнем углу рабочей области — рядом с треем.
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
        }
        // Стартовый размер — только на первый кадр; настоящий считает FitToContent по содержимому.
        double scale = GetDpiForSystem() / 96.0;
        int w = (int)(MinWidthDip * scale), h = (int)(430 * scale);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + area.Width - w - 12, area.Y + area.Height - h - 12, w, h));

        // Предпросмотр по мере ввода: TextChanged внутреннего TextBox (Value у NumberBox меняется только по Enter/фокусу) и стрелки.
        ((FrameworkElement)Content).Loaded += (_, _) =>
        {
            foreach (var box in (NumberBox[])[LimitInput, RemainingInput])
            {
                if (FindTextBox(box) is { } tb) tb.TextChanged += (_, _) => ShowStatus();
                box.ValueChanged += (_, _) => ShowStatus();
            }
        };

        ((FrameworkElement)Content).Loaded += (_, _) => FitToContent();
    }

    const double MinWidthDip = 340, MaxWidthDip = 600;

    /// <summary>
    /// Размер окна — по содержимому: ширина по самому широкому непереносимому элементу (в пределах Min..Max),
    /// высота — по всему содержимому при этой ширине. Окно остаётся прижатым к правому нижнему углу.
    /// </summary>
    void FitToContent()
    {
        var root = (FrameworkElement)Content;
        if (root.XamlRoot is null) return; // ещё не на экране
        double s = root.XamlRoot.RasterizationScale;

        // Строка статуса переносится и бывает длинной (текст ошибки) — ширину окна она задавать не должна.
        var statusVisibility = StatusText.Visibility;
        StatusText.Visibility = Visibility.Collapsed;
        root.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        StatusText.Visibility = statusVisibility;
        double widthDip = Math.Clamp(Math.Ceiling(root.DesiredSize.Width), MinWidthDip, MaxWidthDip);

        root.Measure(new Windows.Foundation.Size(widthDip, double.PositiveInfinity));
        // Не выше рабочей области: иначе заголовок уедет за верхний край экрана. Лишнее прокрутит ScrollViewer.
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int maxHeight = area.Height - 24 - (AppWindow.Size.Height - AppWindow.ClientSize.Height);
        var size = new Windows.Graphics.SizeInt32((int)Math.Ceiling(widthDip * s), Math.Min(maxHeight, (int)Math.Ceiling(root.DesiredSize.Height * s)));
        if (size.Width == AppWindow.ClientSize.Width && size.Height == AppWindow.ClientSize.Height) return;

        AppWindow.ResizeClient(size);
        var outer = AppWindow.Size;
        AppWindow.Move(new Windows.Graphics.PointInt32(area.X + area.Width - outer.Width - 12, area.Y + area.Height - outer.Height - 12));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForSystem();

    void Reveal_Toggled(object sender, RoutedEventArgs e) =>
        PasswordInput.PasswordRevealMode = ((Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)sender).IsChecked == true
            ? Microsoft.UI.Xaml.Controls.PasswordRevealMode.Visible
            : Microsoft.UI.Xaml.Controls.PasswordRevealMode.Hidden;

    double CurrentRemainingGb() => Math.Round(Math.Max(0, _settings.LimitGb - _settings.UsedBytes / Settings.BytesPerGb), 2);

    /// <summary>Свежие данные после опроса/сохранения. percentLeft == null — данных ещё не было.</summary>
    public void Refresh(string status, double? percentLeft, bool error, RouterSnapshot? snap, bool foreignRouter)
    {
        (_status, _percentLeft, _error) = (status, percentLeft, error);
        SimText.Text = string.IsNullOrEmpty(snap?.SimNumber) ? "Номер SIM: —" : snap.SimNumber;

        NewRouterButton.Visibility = foreignRouter ? Visibility.Visible : Visibility.Collapsed;

        // До первого ответа роутера показывать нечего — в XAML шапка скрыта.
        RouterHeader.Visibility = snap is null ? Visibility.Collapsed : Visibility.Visible;
        BatteryLevel.Visibility = snap?.BatteryPercent is null ? Visibility.Collapsed : Visibility.Visible;
        if (snap?.BatteryPercent is { } battery)
        {
            BatteryLevel.Glyph = Glyphs.Battery(battery, snap.Charging);
            ToolTipService.SetToolTip(BatteryLevel, new ToolTip { Content = $"Заряд {battery}%, {(snap.Charging ? "заряжается" : "не заряжается")}" });
        }
        if (snap is not null)
        {
            SignalStatus.Glyph = Glyphs.Signal(snap.SignalLevel);
            RoamingIcon.Visibility = snap.Roaming ? Visibility.Visible : Visibility.Collapsed;
            NetworkIcon.Visibility = snap.Lte ? Visibility.Visible : Visibility.Collapsed;
            // На всю группу: значки 4G и роуминга перекрывают полоски сигнала.
            ToolTipService.SetToolTip(SignalGroup, new ToolTip { Content = SignalTip(snap) });
        }

        if (ReadNumber(LimitInput) == _shownLimit) LimitInput.Value = _shownLimit = _settings.LimitGb;
        if (ReadNumber(RemainingInput) == _shownRemaining) RemainingInput.Value = _shownRemaining = CurrentRemainingGb();
        ShowStatus();
    }

    /// <summary>Строка статуса и прогресс-бар: по введённым числам, если лимит/остаток правят, иначе — последнее от опроса.</summary>
    void ShowStatus()
    {
        double limit = ReadNumber(LimitInput), remaining = ReadNumber(RemainingInput);
        bool edited = (limit != _shownLimit || remaining != _shownRemaining) && limit > 0 && remaining >= 0;
        double? percent = edited ? Math.Clamp(remaining / limit * 100, 0, 100) : _percentLeft;

        StatusText.Text = edited ? $"Осталось {remaining:0.##} из {limit:0.##} ГБ ({percent:0.#}%) — не сохранено" : _status;
        StatusBar.IsIndeterminate = percent is null && !_error;
        StatusBar.ShowError = _error && !edited;
        if (percent is { } p)
        {
            StatusBar.Value = p;
            var c = TrayIconRenderer.ColorFor(p, TrayIconRenderer.IsAppsLight()); // фон окна — по теме приложений
            StatusBar.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(c.A, c.R, c.G, c.B));
        }
        FitToContent();
    }

    static string SignalTip(RouterSnapshot s)
    {
        if (s.SignalLevel is not { } level) return "Нет сети";
        string F(double? v, string unit) => v is { } d ? $"{d:0.00} {unit}" : "—";
        string tip = $"Уровень {level}/4 · RSRP {F(s.Rsrp, "dBm")} · RSRQ {F(s.Rsrq, "dB")} · SNR {F(s.Snr, "dB")}";
        if (s.Lte) tip += " · 4G";
        if (s.Roaming) tip += " · роуминг";
        return tip;
    }

    // Value и Text у NumberBox обновляются только по Enter/потере фокуса — читаем то, что сейчас набрано во внутреннем TextBox.
    static double ReadNumber(NumberBox box)
    {
        string text = FindTextBox(box)?.Text ?? box.Text;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) ? v : box.Value;
    }

    static TextBox? FindTextBox(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBox tb) return tb;
            if (FindTextBox(child) is { } found) return found;
        }
        return null;
    }

    void NewRouter_Click(object sender, RoutedEventArgs e) => _onNewRouter();

    void Renew_Click(object sender, RoutedEventArgs e) => RemainingInput.Value = ReadNumber(LimitInput);

    void Save_Click(object sender, RoutedEventArgs e)
    {
        // Новый пароль — возможно, новый роутер: следующий опрос примет его MAC.
        bool passwordChanged = PasswordInput.Password != _settings.Password;
        if (passwordChanged) _settings.AcceptNewRouter = true;
        _settings.Password = PasswordInput.Password;
        double limitIn = ReadNumber(LimitInput), remainingIn = ReadNumber(RemainingInput);
        double limit = !double.IsNaN(limitIn) && limitIn > 0 ? limitIn : _shownLimit;
        double remaining = double.IsNaN(remainingIn) || remainingIn < 0 ? _shownRemaining : remainingIn;
        // Трогаем счётчик, только если пользователь что-то поменял, — иначе не теряем трафик, набежавший пока окно открыто.
        bool trafficChanged = limit != _shownLimit || remaining != _shownRemaining;
        if (trafficChanged)
        {
            // Без Math.Max(0, …): после продления остаток бывает больше лимита (перенос с прошлого пакета, 25,39 из 25).
            // Тогда «израсходовано» отрицательное, а процент в трее и в окне упирается в 100%.
            _settings.UsedBytes = (limit - remaining) * Settings.BytesPerGb;
            // Введённый остаток уже учитывает всё, что утекло до этой минуты: следующий опрос только возьмёт новую базу.
            _settings.LastRouterTotal = null;
        }
        _settings.LimitGb = limit;
        _settings.AutoStart = AutoStartInput.IsOn;
        _settings.Save();
        _settings.ApplyAutoStart();
        Close();
        _onSaved(passwordChanged || trafficChanged);
    }
}
