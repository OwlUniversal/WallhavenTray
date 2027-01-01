using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WallhavenTray;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);

        using var mutex = new Mutex(true, "WallhavenTray_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
            return;

        Application.Run(new TrayAppContext());
    }
}

public sealed class AppSettings
{
    // Wallhaven query syntax: "+nature +landscape", "cyberpunk", "#minimalism", etc.
    public string Tags { get; set; } = "+landscape +nature";
    public string MinResolution { get; set; } = "1920x1080";
    public string Ratios { get; set; } = "16x9";      // e.g. "16x9" or "16x9,16x10", blank = any
    public string Categories { get; set; } = "111";   // General=100, Anime=010, People=001
    public string Purity { get; set; } = "100";       // SFW=100, Sketchy=010, NSFW=001 (requires API key)
    public int IntervalMinutes { get; set; } = 0;     // 0 = manual only
    public bool SmoothTransition { get; set; } = true; // Uses Windows fade transition
    public string ApiKey { get; set; } = "";          // Optional
}

public sealed class TrayAppContext : ApplicationContext
{
    private static readonly HttpClient Http = CreateHttpClient();

    private readonly string _appDir;
    private readonly string _settingsPath;
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _appIcon;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly ToolStripMenuItem _fetchItem;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _smoothMenuItem;

    private AppSettings _settings;
    private bool _isFetching;

    public TrayAppContext()
    {
        _appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WallhavenTray");
        Directory.CreateDirectory(_appDir);
        _settingsPath = Path.Combine(_appDir, "settings.json");

        _settings = LoadSettings();
        _appIcon = CreateTrayIcon();

        _statusItem = new ToolStripMenuItem("Tags: " + _settings.Tags) { Enabled = false };
        _fetchItem = new ToolStripMenuItem("Next Wallpaper", null, async (_, _) => await FetchAndSetWallpaperAsync());

        _smoothMenuItem = new ToolStripMenuItem("Smooth Transition")
        {
            CheckOnClick = true,
            Checked = _settings.SmoothTransition
        };
        _smoothMenuItem.CheckedChanged += (_, _) =>
        {
            _settings.SmoothTransition = _smoothMenuItem.Checked;
            SaveSettings(_settings);
        };

        var settingsItem = new ToolStripMenuItem("Settings...", null, (_, _) => OpenSettings());
        var openFolderItem = new ToolStripMenuItem("Open Wallpaper Folder", null, (_, _) =>
            System.Diagnostics.Process.Start("explorer.exe", _appDir));
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => ExitThread());

        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            _statusItem,
            new ToolStripSeparator(),
            _fetchItem,
            _smoothMenuItem,
            settingsItem,
            openFolderItem,
            new ToolStripSeparator(),
            exitItem
        ]);

        _trayIcon = new NotifyIcon
        {
            Icon = _appIcon,
            Text = "Wallhaven Tray (Left-click for next wallpaper)",
            ContextMenuStrip = menu,
            Visible = true
        };

        _trayIcon.MouseClick += async (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                await FetchAndSetWallpaperAsync();
        };

        _timer = new System.Windows.Forms.Timer();
        _timer.Tick += async (_, _) => await FetchAndSetWallpaperAsync();
        ApplySettingsToUi();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WallhavenTray/1.0");
        return client;
    }

    private void ApplySettingsToUi()
    {
        _timer.Stop();
        if (_settings.IntervalMinutes > 0)
        {
            _timer.Interval = _settings.IntervalMinutes * 60 * 1000;
            _timer.Start();
        }

        _smoothMenuItem.Checked = _settings.SmoothTransition;

        string label = _settings.Tags.Length > 32
            ? _settings.Tags[..32] + "..."
            : _settings.Tags;
        _statusItem.Text = string.IsNullOrWhiteSpace(label) ? "Tags: (random)" : $"Tags: {label}";
    }

    private async Task FetchAndSetWallpaperAsync()
    {
        if (_isFetching) return;
        _isFetching = true;
        _fetchItem.Enabled = false;
        _trayIcon.Text = "Wallhaven Tray - Fetching...";

        try
        {
            string url = BuildSearchUrl();
            using var response = await Http.GetAsync(url);

            if ((int)response.StatusCode == 429)
            {
                ShowBalloon("Rate Limited", "Wallhaven API rate limit reached. Try again in a minute.", ToolTipIcon.Warning);
                return;
            }

            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync();
            var searchResult = JsonSerializer.Deserialize<WallhavenSearchResponse>(json);

            if (searchResult?.Data == null || searchResult.Data.Count == 0)
            {
                ShowBalloon("No Wallpapers Found", $"No results for query: \"{_settings.Tags}\"", ToolTipIcon.Info);
                return;
            }

            var chosen = searchResult.Data[Random.Shared.Next(searchResult.Data.Count)];
            string ext = Path.GetExtension(new Uri(chosen.Path).AbsolutePath);
            if (string.IsNullOrEmpty(ext)) ext = ".jpg";

            string targetFile = Path.Combine(_appDir, $"wallpaper_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{ext}");

            byte[] imageBytes = await Http.GetByteArrayAsync(chosen.Path);
            await File.WriteAllBytesAsync(targetFile, imageBytes);

            SetWindowsWallpaper(targetFile, _settings.SmoothTransition);
            CleanupOldWallpapers();

            _trayIcon.Text = $"Wallhaven Tray ({chosen.Resolution})";
        }
        catch (Exception ex)
        {
            ShowBalloon("Wallhaven Error", ex.Message, ToolTipIcon.Error);
            _trayIcon.Text = "Wallhaven Tray - Error";
        }
        finally
        {
            _fetchItem.Enabled = true;
            _isFetching = false;
        }
    }

    private string BuildSearchUrl()
    {
        var queryParams = new List<string>
        {
            "sorting=random",
            $"categories={Uri.EscapeDataString(_settings.Categories)}",
            $"purity={Uri.EscapeDataString(_settings.Purity)}"
        };

        if (!string.IsNullOrWhiteSpace(_settings.Tags))
            queryParams.Add($"q={Uri.EscapeDataString(_settings.Tags.Trim())}");

        if (!string.IsNullOrWhiteSpace(_settings.MinResolution))
            queryParams.Add($"atleast={Uri.EscapeDataString(_settings.MinResolution.Trim())}");

        if (!string.IsNullOrWhiteSpace(_settings.Ratios))
            queryParams.Add($"ratios={Uri.EscapeDataString(_settings.Ratios.Trim())}");

        if (!string.IsNullOrWhiteSpace(_settings.ApiKey))
            queryParams.Add($"apikey={Uri.EscapeDataString(_settings.ApiKey.Trim())}");

        return "https://wallhaven.cc/api/v1/search?" + string.Join("&", queryParams);
    }

    // Keep the 2 most recent wallpapers so Windows doesn't lose the outgoing image mid-fade
    private void CleanupOldWallpapers()
    {
        var files = new DirectoryInfo(_appDir)
            .GetFiles("wallpaper_*")
            .OrderByDescending(f => f.CreationTimeUtc)
            .Skip(2);

        foreach (var file in files)
        {
            try { file.Delete(); } catch { /* ignore locked files */ }
        }
    }

    private void OpenSettings()
    {
        using var dialog = new SettingsForm(_settings);
        if (dialog.ShowDialog() == DialogResult.OK)
        {
            _settings = dialog.UpdatedSettings;
            SaveSettings(_settings);
            ApplySettingsToUi();
        }
    }

    private void ShowBalloon(string title, string message, ToolTipIcon icon)
    {
        _trayIcon.ShowBalloonTip(3000, title, message, icon);
    }

    private AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch { /* fall back to defaults */ }
        return new AppSettings();
    }

    private void SaveSettings(AppSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_settingsPath, json);
    }

    protected override void ExitThreadCore()
    {
        _timer.Stop();
        _timer.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _appIcon.Dispose();
        base.ExitThreadCore();
    }

    // --- Windows Wallpaper APIs ---
    private static void SetWindowsWallpaper(string filePath, bool smoothTransition)
    {
        if (smoothTransition)
        {
            try
            {
                SetWallpaperSmooth(filePath);
                return;
            }
            catch
            {
                // Fall back to instant change if ActiveDesktop fails
            }
        }

        const int SPI_SETDESKWALLPAPER = 0x0014;
        const int SPIF_UPDATEINIFILE = 0x01;
        const int SPIF_SENDCHANGE = 0x02;

        if (!SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, filePath, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static void SetWallpaperSmooth(string filePath)
    {
        // Wake up Explorer's WorkerW transition layer on Win10/11
        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
        {
            const uint SMTO_NORMAL = 0x0000;
            SendMessageTimeout(progman, 0x052C, new UIntPtr(0x0D), new IntPtr(0x01), SMTO_NORMAL, 500, out _);
        }

        Guid clsidActiveDesktop = new("75048700-EF1F-11D0-9888-006097DEACF9");
        Guid iidActiveDesktop = new("F490EB00-1240-11D1-9888-006097DEACF9");
        const uint CLSCTX_INPROC_SERVER = 1;

        var desktop = (IActiveDesktop)CoCreateInstance(clsidActiveDesktop, IntPtr.Zero, CLSCTX_INPROC_SERVER, iidActiveDesktop);
        try
        {
            desktop.SetWallpaper(filePath, 0);
            desktop.ApplyChanges(AD_APPLY.ALL);
        }
        finally
        {
            Marshal.ReleaseComObject(desktop);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    [DllImport("ole32.dll", ExactSpelling = true, PreserveSig = false)]
    [return: MarshalAs(UnmanagedType.Interface)]
    private static extern object CoCreateInstance(
        [In, MarshalAs(UnmanagedType.LPStruct)] Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        [In, MarshalAs(UnmanagedType.LPStruct)] Guid riid);

    [Flags]
    private enum AD_APPLY : uint
    {
        SAVE = 0x00000001,
        HTMLGEN = 0x00000002,
        REFRESH = 0x00000004,
        ALL = SAVE | HTMLGEN | REFRESH
    }

    [ComImport]
    [Guid("F490EB00-1240-11D1-9888-006097DEACF9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActiveDesktop
    {
        void ApplyChanges(AD_APPLY dwFlags);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszWallpaper, int cchWallpaper, int dwReserved);
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string pwszWallpaper, int dwReserved);
    }

    // --- Programmatic Tray Icon ---
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var bgBrush = new LinearGradientBrush(
            new Rectangle(0, 0, 32, 32),
            Color.FromArgb(30, 136, 229),
            Color.FromArgb(21, 101, 192),
            45f);
        g.FillEllipse(bgBrush, 1, 1, 30, 30);

        using var font = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("W", font, Brushes.White, new RectangleF(0, 1, 32, 32), sf);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}

public sealed class SettingsForm : Form
{
    private readonly TextBox _tagsBox;
    private readonly TextBox _resBox;
    private readonly TextBox _ratiosBox;
    private readonly NumericUpDown _intervalBox;
    private readonly CheckBox _smoothTransitionBox;
    private readonly CheckBox _catGeneral;
    private readonly CheckBox _catAnime;
    private readonly CheckBox _catPeople;
    private readonly TextBox _apiKeyBox;

    public AppSettings UpdatedSettings { get; private set; }

    public SettingsForm(AppSettings current)
    {
        UpdatedSettings = current;

        Text = "Wallhaven Tray Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(390, 360);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 2,
            RowCount = 9
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _tagsBox = new TextBox { Dock = DockStyle.Fill, Text = current.Tags };
        _resBox = new TextBox { Dock = DockStyle.Fill, Text = current.MinResolution };
        _ratiosBox = new TextBox { Dock = DockStyle.Fill, Text = current.Ratios };
        _intervalBox = new NumericUpDown
        {
            Dock = DockStyle.Left,
            Width = 80,
            Minimum = 0,
            Maximum = 1440,
            Value = Math.Clamp(current.IntervalMinutes, 0, 1440)
        };
        _smoothTransitionBox = new CheckBox
        {
            Text = "Smooth fade transition (Windows effects)",
            AutoSize = true,
            Checked = current.SmoothTransition
        };
        _apiKeyBox = new TextBox { Dock = DockStyle.Fill, Text = current.ApiKey, UseSystemPasswordChar = true };

        _catGeneral = new CheckBox { Text = "General", AutoSize = true, Checked = current.Categories.ElementAtOrDefault(0) == '1' };
        _catAnime = new CheckBox { Text = "Anime", AutoSize = true, Checked = current.Categories.ElementAtOrDefault(1) == '1' };
        _catPeople = new CheckBox { Text = "People", AutoSize = true, Checked = current.Categories.ElementAtOrDefault(2) == '1' };

        var catPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        catPanel.Controls.AddRange([_catGeneral, _catAnime, _catPeople]);

        var hint = new Label
        {
            Text = "Tip: Use +tag to require, -tag to exclude (e.g. +cyberpunk -anime)",
            ForeColor = Color.DimGray,
            AutoSize = true,
            Font = new Font(Font.FontFamily, 8f)
        };

        layout.Controls.Add(new Label { Text = "Tags / Query:", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 0);
        layout.Controls.Add(_tagsBox, 1, 0);
        layout.Controls.Add(hint, 1, 1);

        layout.Controls.Add(new Label { Text = "Min Resolution:", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 2);
        layout.Controls.Add(_resBox, 1, 2);

        layout.Controls.Add(new Label { Text = "Aspect Ratios:", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 3);
        layout.Controls.Add(_ratiosBox, 1, 3);

        layout.Controls.Add(new Label { Text = "Categories:", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 4);
        layout.Controls.Add(catPanel, 1, 4);

        layout.Controls.Add(new Label { Text = "Auto-rotate (min):", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 5);
        layout.Controls.Add(_intervalBox, 1, 5);

        layout.Controls.Add(new Label { Text = "Transition:", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 6);
        layout.Controls.Add(_smoothTransitionBox, 1, 6);

        layout.Controls.Add(new Label { Text = "API Key (optional):", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 7);
        layout.Controls.Add(_apiKeyBox, 1, 7);

        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft
        };
        var okBtn = new Button { Text = "Save", DialogResult = DialogResult.OK, Width = 80 };
        var cancelBtn = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 80 };
        btnPanel.Controls.AddRange([okBtn, cancelBtn]);
        layout.Controls.Add(btnPanel, 1, 8);

        AcceptButton = okBtn;
        CancelButton = cancelBtn;

        okBtn.Click += (_, _) =>
        {
            string cats =
                (_catGeneral.Checked ? "1" : "0") +
                (_catAnime.Checked ? "1" : "0") +
                (_catPeople.Checked ? "1" : "0");
            if (cats == "000") cats = "111";

            UpdatedSettings = new AppSettings
            {
                Tags = _tagsBox.Text.Trim(),
                MinResolution = _resBox.Text.Trim(),
                Ratios = _ratiosBox.Text.Trim(),
                Categories = cats,
                Purity = current.Purity,
                IntervalMinutes = (int)_intervalBox.Value,
                SmoothTransition = _smoothTransitionBox.Checked,
                ApiKey = _apiKeyBox.Text.Trim()
            };
        };

        Controls.Add(layout);
    }
}

public sealed class WallhavenSearchResponse
{
    [JsonPropertyName("data")]
    public List<WallhavenWallpaper> Data { get; set; } = [];
}

public sealed class WallhavenWallpaper
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("resolution")]
    public string Resolution { get; set; } = "";
}