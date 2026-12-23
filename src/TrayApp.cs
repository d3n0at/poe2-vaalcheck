using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VaalCheck;

public sealed class TrayApp : ApplicationContext
{
    private const long MaxLogBytes = 1024 * 1024; // 1 МБ
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "PoE2PriceConverter";

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly string _baseDir;
    private readonly string _dictPath;
    private readonly string _logPath;

    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _enabledItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly ClipboardWatcher _watcher;

    private readonly Icon _iconOk;
    private readonly Icon _iconOff;
    private readonly Icon _iconErr;

    private ItemConverter? _converter;
    private bool _enabled = true;

    private readonly string _settingsPath;
    private readonly Settings _settings;
    private readonly ToolStripMenuItem _updateItem;
    private readonly System.Windows.Forms.Timer _updateTimer;

    public TrayApp()
    {
        _baseDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        _dictPath = Path.Combine(_baseDir, "dict_uk_en.json");
        _logPath = Path.Combine(_baseDir, "VaalCheck.log");
        _settingsPath = Path.Combine(_baseDir, "settings.json");
        _settings = Settings.Load(_settingsPath);

        _iconOk = BuildIcon(IconState.On);
        _iconOff = BuildIcon(IconState.Off);
        _iconErr = BuildIcon(IconState.Error);

        _enabledItem = new ToolStripMenuItem("Увімкнено") { Checked = true, CheckOnClick = true };
        _enabledItem.CheckedChanged += (_, _) =>
        {
            _enabled = _enabledItem.Checked;
            UpdateIconState();
        };

        var reloadItem = new ToolStripMenuItem("Перечитати словник");
        reloadItem.Click += (_, _) => LoadDictionary();

        var openLogItem = new ToolStripMenuItem("Відкрити журнал");
        openLogItem.Click += (_, _) => OpenLog();

        _autostartItem = new ToolStripMenuItem("Запуск разом із Windows")
        {
            Checked = IsAutostartEnabled(),
            CheckOnClick = true
        };
        _autostartItem.CheckedChanged += (_, _) => SetAutostart(_autostartItem.Checked);

        _updateItem = new ToolStripMenuItem("Завантажити нову версію") { Visible = false };
        _updateItem.Font = new Font(_updateItem.Font, FontStyle.Bold);
        _updateItem.Click += (_, _) => OpenUrl(UpdateChecker.ReleasePage);

        var checkUpdatesItem = new ToolStripMenuItem("Повідомляти про нові версії")
        {
            Checked = _settings.CheckUpdates,
            CheckOnClick = true
        };

        var siteItem = new ToolStripMenuItem("Сторінка програми");
        siteItem.Click += (_, _) => OpenUrl("https://poe2uai.0at.net/vaalcheck/");

        var exitItem = new ToolStripMenuItem("Вихід");
        exitItem.Click += (_, _) => ExitThread();

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[]
        {
            _updateItem,
            _enabledItem,
            reloadItem,
            openLogItem,
            new ToolStripSeparator(),
            _autostartItem,
            checkUpdatesItem,
            siteItem,
            new ToolStripSeparator(),
            exitItem
        });

        _trayIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Visible = true
        };

        _trayIcon.BalloonTipClicked += (_, _) => OpenUrl(UpdateChecker.ReleasePage);

        LoadDictionary();
        _watcher = new ClipboardWatcher(OnClipboardText);

        // перша перевірка за кілька секунд після запуску, далі раз на добу
        _updateTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = 24 * 60 * 60 * 1000;
            await CheckForUpdateAsync();
        };
        _updateTimer.Enabled = _settings.CheckUpdates;
        checkUpdatesItem.CheckedChanged += (_, _) =>
        {
            _settings.CheckUpdates = checkUpdatesItem.Checked;
            SaveSettings();
            _updateTimer.Interval = 5000;
            _updateTimer.Enabled = checkUpdatesItem.Checked;
        };
    }

    private async Task CheckForUpdateAsync()
    {
        try
        {
            var latest = await UpdateChecker.GetLatestAsync();
            if (!_settings.CheckUpdates || latest is null || latest <= UpdateChecker.Current) return;

            _updateItem.Text = $"Завантажити нову версію {latest}";
            _updateItem.Visible = true;
            if (_settings.NotifiedVersion == latest.ToString()) return;

            _trayIcon.ShowBalloonTip(10000, $"Вийшла VaalCheck {latest}",
                "Натисніть, щоб відкрити сторінку завантаження.", ToolTipIcon.Info);
            WriteLog($"Вийшла нова версія {latest}, зараз {UpdateChecker.Current}");
            _settings.NotifiedVersion = latest.ToString();
            SaveSettings();
        }
        catch (Exception ex)
        {
            WriteLog($"Не вдалося перевірити оновлення: {ex.Message}");
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Save(_settingsPath);
        }
        catch (Exception ex)
        {
            WriteLog($"Не вдалося зберегти налаштування: {ex.Message}");
        }
    }

    private void LoadDictionary()
    {
        try
        {
            if (!File.Exists(_dictPath))
            {
                _converter = null;
                WriteLog($"ПОМИЛКА: словник не знайдено: {_dictPath}");
            }
            else
            {
                var sw = Stopwatch.StartNew();
                _converter = ItemConverter.Load(_dictPath);
                _converter.ConvertText(_converter.Trigger + "Warmup\n+10"); // прогрів JIT
                sw.Stop();
                WriteLog($"Словник завантажено ({_converter.Version}): шаблонів {_converter.TemplateCount}, точних {_converter.ExactCount} за {sw.ElapsedMilliseconds} мс");
            }
        }
        catch (Exception ex)
        {
            _converter = null;
            WriteLog($"ПОМИЛКА завантаження словника: {ex.Message}");
        }
        UpdateIconState();
    }

    private void OnClipboardText(string text, Stopwatch sw)
    {
        if (!_enabled || _converter is null) return;
        if (!_converter.IsTriggered(text)) return;

        var res = _converter.ConvertText(text);
        if (res is null) return;

        bool wrote = _watcher.TryWriteUnicodeText(res.Text);
        sw.Stop();

        var ms = sw.Elapsed.TotalMilliseconds;
        if (!wrote)
        {
            WriteLog($"ПОМИЛКА запису в буфер ({ms:F1} мс, рядків {res.TotalLines})");
            return;
        }

        if (res.Unmatched.Count == 0)
        {
            WriteLog($"OK {ms:F1} мс | рядків: {res.TotalLines}, невпізнано: 0");
        }
        else
        {
            var details = string.Join(Environment.NewLine, res.Unmatched.Select(u => "  ? " + u));
            WriteLog($"OK {ms:F1} мс | рядків: {res.TotalLines}, невпізнано: {res.Unmatched.Count}{Environment.NewLine}{details}");
        }
    }

    private void UpdateIconState()
    {
        if (_converter is null)
        {
            _trayIcon.Icon = _iconErr;
            _trayIcon.Text = "VaalCheck: нема словника";
        }
        else if (!_enabled)
        {
            _trayIcon.Icon = _iconOff;
            _trayIcon.Text = "VaalCheck: вимкнено";
        }
        else
        {
            _trayIcon.Icon = _iconOk;
            _trayIcon.Text = "VaalCheck: працює";
        }
    }

    private void OpenLog()
    {
        try
        {
            if (!File.Exists(_logPath))
            {
                File.WriteAllText(_logPath, "");
            }
            Process.Start(new ProcessStartInfo(_logPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            WriteLog($"Не вдалося відкрити журнал: {ex.Message}");
        }
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            WriteLog($"Не вдалося відкрити {url}: {ex.Message}");
        }
    }

    private void WriteLog(string message)
    {
        try
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
            File.AppendAllText(_logPath, line);
            var fi = new FileInfo(_logPath);
            if (fi.Exists && fi.Length > MaxLogBytes)
            {
                var all = File.ReadAllBytes(_logPath);
                int cut = all.Length / 2;
                while (cut < all.Length && all[cut] != (byte)'\n') cut++;
                if (cut < all.Length) cut++;
                File.WriteAllBytes(_logPath, all[cut..]);
            }
        }
        catch
        {
            // Ігноруємо помилки запису журналу, щоб не зупиняти буфер
        }
    }

    private static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(RunValueName) is string s && !string.IsNullOrEmpty(s);
        }
        catch
        {
            return false;
        }
    }

    private void SetAutostart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key is null) return;
            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    key.SetValue(RunValueName, $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue(RunValueName, false);
            }
        }
        catch (Exception ex)
        {
            WriteLog($"Не вдалося змінити автозапуск: {ex.Message}");
        }
    }

    private enum IconState { On, Off, Error }

    /// <summary>Vaal Orb: звичайний = працює, сірий = вимкнено, з червоним кружком = нема словника.</summary>
    private static Icon BuildIcon(IconState state)
    {
        var size = SystemInformation.SmallIconSize;
        using var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("icon.ico")!;
        using var orb = new Icon(stream, size);
        using var src = orb.ToBitmap();
        using var bmp = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using var attrs = new ImageAttributes();
            if (state != IconState.On)
            {
                attrs.SetColorMatrix(new ColorMatrix(new[]
                {
                    new[] { 0.30f, 0.30f, 0.30f, 0f, 0f },
                    new[] { 0.59f, 0.59f, 0.59f, 0f, 0f },
                    new[] { 0.11f, 0.11f, 0.11f, 0f, 0f },
                    new[] { 0f, 0f, 0f, 0.65f, 0f },
                    new[] { 0f, 0f, 0f, 0f, 1f }
                }));
            }
            g.DrawImage(src, new Rectangle(Point.Empty, size), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
            if (state == IconState.Error)
            {
                float d = size.Width * 0.55f;
                using var red = new SolidBrush(Color.FromArgb(220, 53, 69));
                g.FillEllipse(red, size.Width - d, size.Height - d, d - 0.5f, d - 0.5f);
            }
        }
        var hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _updateTimer.Dispose();
            _watcher.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _iconOk.Dispose();
            _iconOff.Dispose();
            _iconErr.Dispose();
        }
        base.Dispose(disposing);
    }
}
