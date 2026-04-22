using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SafeBrowser;

public class MainForm : Form
{
    // ============================================================
    // Dark palette
    // ============================================================
    private static readonly Color C_Bg      = Color.FromArgb(24, 24, 26);
    private static readonly Color C_Panel   = Color.FromArgb(37, 37, 40);
    private static readonly Color C_Ctrl    = Color.FromArgb(45, 45, 48);
    private static readonly Color C_Fg      = Color.FromArgb(230, 230, 230);
    private static readonly Color C_Muted   = Color.FromArgb(160, 170, 180);
    private static readonly Color C_Accent  = Color.FromArgb(0, 122, 204);
    private static readonly Color C_Link    = Color.FromArgb(102, 187, 255);
    private static readonly Color C_Border  = Color.FromArgb(63, 63, 70);
    private static readonly Color C_Danger  = Color.FromArgb(170, 60, 60);

    // ============================================================
    // Networking
    // ============================================================
    private static readonly CookieContainer Cookies = new();
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly Dictionary<string, SemaphoreSlim> HostLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, DateTime> HostNextAllowed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object HostLock = new();
    private static readonly Random Rng = new();
    private static readonly HashSet<string> AllowedSchemes = new(StringComparer.OrdinalIgnoreCase) { "http", "https" };

    private const long MaxBytesPerResponse = 10 * 1024 * 1024;
    private const int RequestTimeoutSeconds = 30;
    private const int MinDelayPerHostMs = 500;
    private const int MaxDelayPerHostMs = 1200;
    private const int MaxRetries = 3;

    private static readonly string[] UserAgents = new[]
    {
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/123.0.0.0 Safari/537.36 Edg/123.0.0.0",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:124.0) Gecko/20100101 Firefox/124.0",
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.4 Safari/605.1.15",
    };

    // ============================================================
    // UI fields
    // ============================================================
    private readonly TabControl _tabs;

    // Browser tab
    private readonly TextBox _browserUrl;
    private readonly Button _backBtn, _fwdBtn, _goBtn, _reloadBtn, _stopBtn, _homeBtn, _sendToDlBtn;
    private readonly RichTextBox _reader;
    private readonly Label _readerTitle;
    private readonly ToolStripStatusLabel _browserStatus;
    private readonly List<string> _history = new();
    private int _historyIndex = -1;
    private CancellationTokenSource? _navCts;
    private readonly Dictionary<int, string> _linkMap = new(); // RTF link id -> URL

    // Downloader tab
    private readonly TextBox _dlUrl;
    private readonly Button _dlFetchBtn, _dlDownloadBtn, _dlCancelBtn, _dlOutputBtn, _dlOpenFolderBtn;
    private readonly NumericUpDown _maxLinks, _maxConcurrent;
    private readonly CheckBox _sameDomainOnly, _includeSource, _combineIntoOne;
    private readonly ListView _linksView;
    private readonly Label _outputLabel;
    private readonly ProgressBar _progress;
    private readonly ToolStripStatusLabel _dlStatus;
    private string _outputDir;
    private string? _dlCurrentPageUrl;
    private CancellationTokenSource? _dlCts;

    public MainForm()
    {
        Text = "SafeBrowser";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1060, 720);
        MinimumSize = new Size(880, 560);
        WindowState = FormWindowState.Maximized;
        Font = new Font("Segoe UI", 9f);
        BackColor = C_Bg;
        ForeColor = C_Fg;

        TryApplyIcon();
        TryApplyDarkTitleBar();

        _outputDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SafeBrowser");
        Directory.CreateDirectory(_outputDir);

        // ---- Root layout: TabControl ----
        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            SizeMode = TabSizeMode.Fixed,
            ItemSize = new Size(160, 28),
            Appearance = TabAppearance.Normal,
            DrawMode = TabDrawMode.OwnerDrawFixed
        };
        _tabs.DrawItem += DrawDarkTab;

        var tabBrowser = new TabPage("  Browser ") { BackColor = C_Bg, ForeColor = C_Fg, UseVisualStyleBackColor = false, Padding = new Padding(0) };
        var tabDownloader = new TabPage("  Downloader ") { BackColor = C_Bg, ForeColor = C_Fg, UseVisualStyleBackColor = false, Padding = new Padding(0) };
        _tabs.TabPages.Add(tabBrowser);
        _tabs.TabPages.Add(tabDownloader);

        // ================== Browser tab ==================
        var bNav = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = C_Panel, Padding = new Padding(8, 8, 8, 8) };

        _backBtn    = MakeBtn("\u2190",   new Point(8,  7), 34, C_Ctrl);
        _fwdBtn     = MakeBtn("\u2192",   new Point(46, 7), 34, C_Ctrl);
        _reloadBtn  = MakeBtn("\u27F3",   new Point(84, 7), 34, C_Ctrl);
        _stopBtn    = MakeBtn("\u2715",   new Point(122, 7), 34, C_Ctrl);
        _homeBtn    = MakeBtn("Home",     new Point(160, 7), 54, C_Ctrl);

        _browserUrl = new TextBox
        {
            Location = new Point(222, 9),
            Width = 640,
            BackColor = C_Ctrl,
            ForeColor = C_Fg,
            BorderStyle = BorderStyle.FixedSingle,
            Text = ""
        };
        _browserUrl.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; NavigateFromBar(); } };

        _goBtn = MakeBtn("Go", new Point(866, 7), 48, C_Accent);
        _sendToDlBtn = MakeBtn("\u2193 Downloader", new Point(918, 7), 120, C_Ctrl);

        _backBtn.Click   += (_, _) => HistoryBack();
        _fwdBtn.Click    += (_, _) => HistoryForward();
        _reloadBtn.Click += async (_, _) => { if (_historyIndex >= 0) await NavigateAsync(_history[_historyIndex], pushHistory: false); };
        _stopBtn.Click   += (_, _) => _navCts?.Cancel();
        _homeBtn.Click   += (_, _) => ShowHome();
        _goBtn.Click     += (_, _) => NavigateFromBar();
        _sendToDlBtn.Click += (_, _) =>
        {
            _dlUrl.Text = _browserUrl.Text;
            _tabs.SelectedIndex = 1;
        };

        bNav.Controls.AddRange(new Control[] { _backBtn, _fwdBtn, _reloadBtn, _stopBtn, _homeBtn, _browserUrl, _goBtn, _sendToDlBtn });
        bNav.Resize += (_, _) =>
        {
            int pad = 8;
            int rightStart = bNav.ClientSize.Width - pad - _sendToDlBtn.Width - 4 - _goBtn.Width;
            _goBtn.Left = rightStart;
            _sendToDlBtn.Left = _goBtn.Right + 4;
            _browserUrl.Width = Math.Max(100, _goBtn.Left - _browserUrl.Left - 8);
        };

        var titleBar = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = C_Panel };
        _readerTitle = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = C_Muted,
            Text = "  Start by entering a URL, or press Home",
            AutoEllipsis = true
        };
        titleBar.Controls.Add(_readerTitle);

        _reader = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            DetectUrls = false, // we manage our own safe link handling
            HideSelection = false,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            BackColor = C_Ctrl,
            ForeColor = C_Fg,
            BorderStyle = BorderStyle.None,
            Font = new Font("Segoe UI", 10f),
            Margin = new Padding(0)
        };
        _reader.LinkClicked += Reader_LinkClicked;

        var readerHost = new Panel { Dock = DockStyle.Fill, BackColor = C_Ctrl, Padding = new Padding(10) };
        readerHost.Controls.Add(_reader);

        var bStatus = new StatusStrip { BackColor = C_Panel, ForeColor = C_Fg, SizingGrip = false };
        _browserStatus = new ToolStripStatusLabel("Ready") { ForeColor = C_Muted };
        bStatus.Items.Add(_browserStatus);

        tabBrowser.Controls.Add(readerHost);
        tabBrowser.Controls.Add(titleBar);
        tabBrowser.Controls.Add(bNav);
        tabBrowser.Controls.Add(bStatus);

        // ================== Downloader tab ==================
        var dTop = new Panel { Dock = DockStyle.Top, Height = 100, BackColor = C_Panel, Padding = new Padding(10) };

        var urlLbl = new Label { Text = "URL:", AutoSize = true, Location = new Point(12, 16), ForeColor = C_Fg };
        _dlUrl = new TextBox
        {
            Location = new Point(50, 12),
            Width = 780,
            BackColor = C_Ctrl,
            ForeColor = C_Fg,
            BorderStyle = BorderStyle.FixedSingle,
            Text = "https://"
        };
        _dlFetchBtn = MakeBtn("Fetch Links", new Point(840, 10), 110, C_Accent);
        _dlFetchBtn.Click += async (_, _) => await FetchLinksAsync();

        var opts = new FlowLayoutPanel
        {
            Location = new Point(50, 46),
            Width = 980,
            Height = 40,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = C_Panel,
            WrapContents = false
        };
        opts.Controls.Add(new Label { Text = "Max links:", AutoSize = true, Margin = new Padding(0, 8, 4, 0), ForeColor = C_Fg });
        _maxLinks = new NumericUpDown { Minimum = 0, Maximum = 1000, Value = 50, Width = 70, BackColor = C_Ctrl, ForeColor = C_Fg };
        opts.Controls.Add(_maxLinks);
        opts.Controls.Add(new Label { Text = "  Concurrent:", AutoSize = true, Margin = new Padding(8, 8, 4, 0), ForeColor = C_Fg });
        _maxConcurrent = new NumericUpDown { Minimum = 1, Maximum = 16, Value = 4, Width = 60, BackColor = C_Ctrl, ForeColor = C_Fg };
        opts.Controls.Add(_maxConcurrent);
        _sameDomainOnly = new CheckBox { Text = "Same domain only", AutoSize = true, Checked = true, ForeColor = C_Fg, Margin = new Padding(16, 8, 4, 0) };
        opts.Controls.Add(_sameDomainOnly);
        _includeSource = new CheckBox { Text = "Also save source page", AutoSize = true, Checked = true, ForeColor = C_Fg, Margin = new Padding(16, 8, 4, 0) };
        opts.Controls.Add(_includeSource);
        _combineIntoOne = new CheckBox { Text = "Combine into one file", AutoSize = true, Checked = false, ForeColor = C_Fg, Margin = new Padding(16, 8, 4, 0) };
        opts.Controls.Add(_combineIntoOne);

        dTop.Controls.Add(urlLbl);
        dTop.Controls.Add(_dlUrl);
        dTop.Controls.Add(_dlFetchBtn);
        dTop.Controls.Add(opts);
        dTop.Resize += (_, _) =>
        {
            int pad = 10;
            _dlFetchBtn.Left = dTop.ClientSize.Width - pad - _dlFetchBtn.Width;
            _dlUrl.Width = Math.Max(120, _dlFetchBtn.Left - _dlUrl.Left - 8);
        };

        _linksView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            GridLines = false,
            BackColor = C_Ctrl,
            ForeColor = C_Fg,
            BorderStyle = BorderStyle.FixedSingle
        };
        _linksView.Columns.Add("#", 40);
        _linksView.Columns.Add("URL", 760);
        _linksView.Columns.Add("Status", 180);

        var linksHdr = new Panel { Dock = DockStyle.Top, Height = 32, BackColor = C_Panel };
        linksHdr.Controls.Add(new Label { Text = "Discovered Links", AutoSize = true, Location = new Point(10, 8), ForeColor = C_Fg, Font = new Font(Font, FontStyle.Bold) });
        var selAll = MakeBtn("Select All", new Point(160, 4), 90, C_Ctrl); selAll.Height = 24;
        var selNone = MakeBtn("Select None", new Point(258, 4), 90, C_Ctrl); selNone.Height = 24;
        var openInBrowser = MakeBtn("Open in Browser", new Point(356, 4), 130, C_Ctrl); openInBrowser.Height = 24;
        selAll.Click += (_, _) => SetAllChecked(true);
        selNone.Click += (_, _) => SetAllChecked(false);
        openInBrowser.Click += (_, _) =>
        {
            if (_linksView.SelectedItems.Count == 0) return;
            var url = _linksView.SelectedItems[0].SubItems[1].Text;
            _tabs.SelectedIndex = 0;
            _ = NavigateAsync(url, pushHistory: true);
        };
        linksHdr.Controls.Add(selAll);
        linksHdr.Controls.Add(selNone);
        linksHdr.Controls.Add(openInBrowser);

        var linksPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_Bg };
        linksPanel.Controls.Add(_linksView);
        linksPanel.Controls.Add(linksHdr);

        var dBottom = new Panel { Dock = DockStyle.Bottom, Height = 100, BackColor = C_Panel, Padding = new Padding(10) };
        _outputLabel = new Label
        {
            AutoSize = false,
            Location = new Point(12, 10),
            Width = 1000,
            Height = 20,
            ForeColor = C_Fg,
            Text = "Output: " + _outputDir
        };
        _dlOutputBtn = MakeBtn("Choose Output Folder...", new Point(12, 36), 170, C_Ctrl);
        _dlOpenFolderBtn = MakeBtn("Open Folder", new Point(190, 36), 100, C_Ctrl);
        _dlDownloadBtn   = MakeBtn("Download Selected", new Point(298, 36), 160, C_Accent);
        _dlCancelBtn     = MakeBtn("Cancel", new Point(466, 36), 90, C_Danger);
        _dlCancelBtn.Enabled = false;
        _dlOutputBtn.Click   += (_, _) => ChooseOutputFolder();
        _dlOpenFolderBtn.Click += (_, _) => TryOpenFolder(_outputDir);
        _dlDownloadBtn.Click += async (_, _) => await DownloadSelectedAsync();
        _dlCancelBtn.Click   += (_, _) => _dlCts?.Cancel();

        _progress = new ProgressBar
        {
            Location = new Point(12, 72),
            Width = 1020,
            Height = 14,
            Style = ProgressBarStyle.Continuous
        };

        dBottom.Controls.Add(_outputLabel);
        dBottom.Controls.Add(_dlOutputBtn);
        dBottom.Controls.Add(_dlOpenFolderBtn);
        dBottom.Controls.Add(_dlDownloadBtn);
        dBottom.Controls.Add(_dlCancelBtn);
        dBottom.Controls.Add(_progress);
        dBottom.Resize += (_, _) => _progress.Width = dBottom.ClientSize.Width - 24;

        var dStatus = new StatusStrip { BackColor = C_Panel, ForeColor = C_Fg, SizingGrip = false };
        _dlStatus = new ToolStripStatusLabel("Ready") { ForeColor = C_Muted };
        dStatus.Items.Add(_dlStatus);

        tabDownloader.Controls.Add(linksPanel);
        tabDownloader.Controls.Add(dTop);
        tabDownloader.Controls.Add(dBottom);
        tabDownloader.Controls.Add(dStatus);

        Controls.Add(_tabs);

        ShowHome();
    }

    // ============================================================
    // Dark title bar + icon
    // ============================================================
    private void TryApplyIcon()
    {
        try
        {
            var exeName = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exeName) && File.Exists(exeName))
            {
                var ic = System.Drawing.Icon.ExtractAssociatedIcon(exeName);
                if (ic != null) Icon = ic;
            }
        }
        catch { }
    }

    private void TryApplyDarkTitleBar()
    {
        try
        {
            int useDark = 1;
            DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int));
            DwmSetWindowAttribute(Handle, 19, ref useDark, sizeof(int));
        }
        catch { }
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void DrawDarkTab(object? sender, DrawItemEventArgs e)
    {
        var tc = (TabControl)sender!;
        var page = tc.TabPages[e.Index];
        var rect = tc.GetTabRect(e.Index);
        bool selected = (e.State & DrawItemState.Selected) != 0 || tc.SelectedIndex == e.Index;
        using (var back = new SolidBrush(selected ? C_Ctrl : C_Panel)) e.Graphics.FillRectangle(back, rect);
        using (var pen = new Pen(C_Border)) e.Graphics.DrawRectangle(pen, rect);
        if (selected)
        {
            using var accent = new SolidBrush(C_Accent);
            e.Graphics.FillRectangle(accent, rect.Left, rect.Bottom - 3, rect.Width, 3);
        }
        TextRenderer.DrawText(e.Graphics, page.Text, new Font(Font, selected ? FontStyle.Bold : FontStyle.Regular),
            rect, C_Fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private static Button MakeBtn(string text, Point loc, int width, Color back)
    {
        var b = new Button
        {
            Text = text,
            Location = loc,
            Width = width,
            Height = 28,
            BackColor = back,
            ForeColor = C_Fg,
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false,
            TextAlign = ContentAlignment.MiddleCenter
        };
        b.FlatAppearance.BorderColor = C_Border;
        b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.1f);
        return b;
    }

    // ============================================================
    // Browser: navigation
    // ============================================================
    private void ShowHome()
    {
        _readerTitle.Text = "  Home";
        _reader.Clear();
        _linkMap.Clear();
        _reader.SelectionAlignment = HorizontalAlignment.Left;
        _reader.SelectionFont = new Font("Segoe UI", 16f, FontStyle.Bold);
        _reader.SelectionColor = C_Fg;
        _reader.AppendText("SafeBrowser" + Environment.NewLine);
        _reader.SelectionFont = new Font("Segoe UI", 10f);
        _reader.SelectionColor = C_Muted;
        _reader.AppendText("A private, text-only browser. No JavaScript. No CSS. No images. No tracking." + Environment.NewLine + Environment.NewLine);
        _reader.SelectionFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        _reader.SelectionColor = C_Fg;
        _reader.AppendText("How it works" + Environment.NewLine);
        _reader.SelectionFont = new Font("Segoe UI", 10f);
        _reader.SelectionColor = C_Fg;
        _reader.AppendText(
            "  \u2022 Type a URL above and press Enter.\n" +
            "  \u2022 Only text is fetched; markup is stripped before display.\n" +
            "  \u2022 Links are listed under each page and are safe to click.\n" +
            "  \u2022 Use the Downloader tab to save link text to files.\n\n");
        _reader.SelectionFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        _reader.SelectionColor = C_Fg;
        _reader.AppendText("Quick links" + Environment.NewLine);
        AppendClickableUrl("https://example.com/");
        _reader.AppendText("   ");
        AppendClickableUrl("https://en.wikipedia.org/wiki/Main_Page");
        _reader.AppendText("   ");
        AppendClickableUrl("https://news.ycombinator.com/");
        _reader.AppendText(Environment.NewLine);
        _reader.SelectionStart = 0;
        _browserStatus.Text = "Home";
        UpdateNavButtons();
    }

    private void NavigateFromBar()
    {
        var txt = (_browserUrl.Text ?? "").Trim();
        if (string.IsNullOrEmpty(txt)) return;
        if (!txt.Contains("://", StringComparison.Ordinal)) txt = "https://" + txt;
        _ = NavigateAsync(txt, pushHistory: true);
    }

    private async Task NavigateAsync(string url, bool pushHistory)
    {
        if (!TryValidateUrl(url, out var uri, out var err))
        {
            MessageBox.Show(this, err, "Blocked URL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _navCts?.Cancel();
        _navCts = new CancellationTokenSource(TimeSpan.FromSeconds(RequestTimeoutSeconds * 2));
        var ct = _navCts.Token;

        _browserUrl.Text = uri!.ToString();
        _readerTitle.Text = "  Loading: " + uri;
        _browserStatus.Text = "Loading...";

        try
        {
            Uri? referer = null;
            if (_historyIndex >= 0 && _historyIndex < _history.Count
                && Uri.TryCreate(_history[_historyIndex], UriKind.Absolute, out var r)) referer = r;

            var text = await DownloadTextAsync(uri!, referer, ct) ?? "";
            RenderPage(uri!, text);

            if (pushHistory)
            {
                if (_historyIndex < _history.Count - 1)
                    _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                _history.Add(uri!.ToString());
                _historyIndex = _history.Count - 1;
            }
            _browserStatus.Text = "Loaded " + uri.Host;
        }
        catch (OperationCanceledException)
        {
            _browserStatus.Text = "Stopped.";
            _readerTitle.Text = "  Stopped: " + uri;
        }
        catch (Exception ex)
        {
            _readerTitle.Text = "  Error: " + uri;
            _browserStatus.Text = "Error";
            _reader.Clear();
            _linkMap.Clear();
            _reader.SelectionFont = new Font("Segoe UI", 12f, FontStyle.Bold);
            _reader.SelectionColor = Color.FromArgb(255, 120, 120);
            _reader.AppendText("Failed to load " + uri + Environment.NewLine);
            _reader.SelectionFont = new Font("Segoe UI", 10f);
            _reader.SelectionColor = C_Fg;
            _reader.AppendText(ex.Message + Environment.NewLine);
        }
        finally
        {
            UpdateNavButtons();
        }
    }

    private void HistoryBack()
    {
        if (_historyIndex <= 0) return;
        _historyIndex--;
        _ = NavigateAsync(_history[_historyIndex], pushHistory: false);
    }
    private void HistoryForward()
    {
        if (_historyIndex >= _history.Count - 1) return;
        _historyIndex++;
        _ = NavigateAsync(_history[_historyIndex], pushHistory: false);
    }
    private void UpdateNavButtons()
    {
        _backBtn.Enabled = _historyIndex > 0;
        _fwdBtn.Enabled  = _historyIndex >= 0 && _historyIndex < _history.Count - 1;
        _reloadBtn.Enabled = _historyIndex >= 0;
    }

    // ============================================================
    // Text rendering (no HTML/JS/CSS; only safe plaintext + inline anchors)
    // ============================================================
    private void RenderPage(Uri pageUri, string rawText)
    {
        _reader.Clear();
        _linkMap.Clear();

        _reader.SelectionFont = new Font("Segoe UI", 11f, FontStyle.Bold);
        _reader.SelectionColor = C_Fg;
        _reader.AppendText(pageUri.ToString() + Environment.NewLine);
        _reader.SelectionFont = new Font("Segoe UI", 9f);
        _reader.SelectionColor = C_Muted;
        _reader.AppendText(new string('\u2500', 72) + Environment.NewLine);

        List<(string text, string url)> anchors;
        string body;
        if (LooksLikeHtml(rawText))
        {
            (body, anchors) = HtmlToTextWithAnchors(rawText, pageUri);
        }
        else
        {
            body = rawText;
            anchors = new List<(string, string)>();
        }

        _reader.SelectionFont = new Font("Segoe UI", 10f);
        _reader.SelectionColor = C_Fg;
        _reader.AppendText(body.TrimEnd() + Environment.NewLine);

        if (anchors.Count > 0)
        {
            _reader.SelectionFont = new Font("Segoe UI", 10f, FontStyle.Bold);
            _reader.SelectionColor = C_Fg;
            _reader.AppendText(Environment.NewLine + "Links on this page" + Environment.NewLine);
            _reader.SelectionFont = new Font("Segoe UI", 9f);
            _reader.SelectionColor = C_Muted;
            _reader.AppendText(new string('\u2500', 40) + Environment.NewLine);

            int n = 1;
            foreach (var (text, url) in anchors)
            {
                _reader.SelectionFont = new Font("Segoe UI", 9f);
                _reader.SelectionColor = C_Muted;
                _reader.AppendText($"[{n++}] ");
                var display = string.IsNullOrWhiteSpace(text) ? "(link)" : text;
                _reader.SelectionFont = new Font("Segoe UI", 10f);
                _reader.SelectionColor = C_Fg;
                _reader.AppendText(display + "  ");
                AppendClickableUrl(url);
                _reader.AppendText(Environment.NewLine);
            }
        }

        _reader.SelectionStart = 0;
        _reader.ScrollToCaret();
    }

    private void AppendClickableUrl(string url)
    {
        // The URL itself is the visible, clickable text, so LinkClicked.LinkText == url.
        int start = _reader.TextLength;
        _reader.SelectionFont = new Font("Segoe UI", 10f, FontStyle.Underline);
        _reader.SelectionColor = C_Link;
        _reader.AppendText(url);
        int end = _reader.TextLength;
        _reader.Select(start, end - start);
        SetSelectionAsLink(_reader);
        _reader.Select(_reader.TextLength, 0);
        _reader.SelectionColor = C_Fg;
        _reader.SelectionFont = new Font("Segoe UI", 10f);
    }

    // Win32 interop to mark a selection as a hyperlink, storing the URL behind the visible text.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private struct CHARFORMAT2
    {
        public int cbSize;
        public uint dwMask;
        public uint dwEffects;
        public int yHeight;
        public int yOffset;
        public int crTextColor;
        public byte bCharSet;
        public byte bPitchAndFamily;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szFaceName;
        public ushort wWeight;
        public short sSpacing;
        public int crBackColor;
        public int lcid;
        public uint dwReserved;
        public short sStyle;
        public ushort wKerning;
        public byte bUnderlineType;
        public byte bAnimation;
        public byte bRevAuthor;
        public byte bReserved1;
    }
    private const int WM_USER = 0x400;
    private const int EM_SETCHARFORMAT = WM_USER + 68;
    private const int SCF_SELECTION = 0x0001;
    private const uint CFM_LINK = 0x00000020;
    private const uint CFE_LINK = 0x00000020;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern int SendMessage(IntPtr hWnd, int msg, int wParam, ref CHARFORMAT2 lParam);

    private static void SetSelectionAsLink(RichTextBox rtb)
    {
        var cf = new CHARFORMAT2();
        cf.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(cf);
        cf.dwMask = CFM_LINK;
        cf.dwEffects = CFE_LINK;
        SendMessage(rtb.Handle, EM_SETCHARFORMAT, SCF_SELECTION, ref cf);
    }

    private void Reader_LinkClicked(object? sender, LinkClickedEventArgs e)
    {
        var url = (e.LinkText ?? "").Trim();
        if (string.IsNullOrEmpty(url)) return;
        if (!TryValidateUrl(url, out _, out var err))
        {
            _browserStatus.Text = "Blocked: " + err;
            return;
        }
        _ = NavigateAsync(url, pushHistory: true);
    }

    // ============================================================
    // HTML -> text + anchor list
    // ============================================================
    private static bool LooksLikeHtml(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        var head = s.Length > 2048 ? s.Substring(0, 2048) : s;
        return head.IndexOf("<html", StringComparison.OrdinalIgnoreCase) >= 0
               || head.IndexOf("<!doctype html", StringComparison.OrdinalIgnoreCase) >= 0
               || head.IndexOf("<body", StringComparison.OrdinalIgnoreCase) >= 0
               || head.IndexOf("<p", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static string HtmlToText(string html)
    {
        html = Regex.Replace(html, "<script[\\s\\S]*?</script>", " ", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<style[\\s\\S]*?</style>", " ", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<!--.*?-->", " ", RegexOptions.Singleline);
        html = Regex.Replace(html, "<(br|/p|/div|/h[1-6]|/li|/tr)\\s*/?>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<[^>]+>", " ");
        html = WebUtility.HtmlDecode(html);
        html = Regex.Replace(html, "[ \\t]+", " ");
        html = Regex.Replace(html, "(\\s*\\n\\s*)+", "\n");
        return html.Trim();
    }

    private static (string body, List<(string text, string url)> anchors) HtmlToTextWithAnchors(string html, Uri baseUri)
    {
        // Strip scripts/styles/comments first
        html = Regex.Replace(html, "<script[\\s\\S]*?</script>", " ", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<style[\\s\\S]*?</style>", " ", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<!--.*?-->", " ", RegexOptions.Singleline);

        var anchors = new List<(string text, string url)>();
        // Extract <a href="...">text</a> anchors to a list (text-only), keep text inline.
        var aRegex = new Regex("<a\\b[^>]*?href\\s*=\\s*(?:\"(?<h>[^\"]*)\"|'(?<h>[^']*)'|(?<h>[^\\s>]+))[^>]*>(?<t>[\\s\\S]*?)</a>",
            RegexOptions.IgnoreCase);
        html = aRegex.Replace(html, m =>
        {
            var href = m.Groups["h"].Value;
            var inner = m.Groups["t"].Value;
            var cleanText = Regex.Replace(inner, "<[^>]+>", " ");
            cleanText = WebUtility.HtmlDecode(cleanText);
            cleanText = Regex.Replace(cleanText, "\\s+", " ").Trim();
            href = WebUtility.HtmlDecode(href).Trim();
            if (string.IsNullOrEmpty(href)
                || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                || href.StartsWith("#"))
                return cleanText;
            if (!Uri.TryCreate(baseUri, href, out var abs)) return cleanText;
            if (abs.Scheme != Uri.UriSchemeHttp && abs.Scheme != Uri.UriSchemeHttps) return cleanText;
            var absUrl = abs.GetLeftPart(UriPartial.Query);
            anchors.Add((cleanText, absUrl));
            // Leave plain text in the body; the numbered link list handles navigation.
            return cleanText;
        });

        // Finish conversion to plain text
        html = Regex.Replace(html, "<(br|/p|/div|/h[1-6]|/li|/tr)\\s*/?>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<[^>]+>", " ");
        html = WebUtility.HtmlDecode(html);
        html = Regex.Replace(html, "[ \\t]+", " ");
        html = Regex.Replace(html, "(\\s*\\n\\s*)+", "\n");
        var body = html.Trim();

        // Deduplicate anchors by URL, preserving order
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<(string, string)>();
        foreach (var a in anchors)
            if (seen.Add(a.url)) unique.Add(a);

        return (body, unique);
    }

    // ============================================================
    // URL validation
    // ============================================================
    private static bool TryValidateUrl(string input, out Uri? uri, out string error)
    {
        uri = null; error = "";
        if (string.IsNullOrWhiteSpace(input)) { error = "Empty URL"; return false; }
        if (!Uri.TryCreate(input, UriKind.Absolute, out var u)) { error = "Invalid URL"; return false; }
        if (!AllowedSchemes.Contains(u.Scheme)) { error = "Only http/https allowed"; return false; }
        if (u.IsFile || u.IsLoopback) { error = "Local/loopback blocked"; return false; }
        if (IPAddress.TryParse(u.Host, out var ip) && IsPrivateOrReserved(ip)) { error = "Private/reserved IP blocked"; return false; }
        uri = u;
        return true;
    }

    private static bool IsPrivateOrReserved(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            if (b[0] == 10) return true;
            if (b[0] == 127) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 0) return true;
            if (b[0] >= 224) return true;
        }
        else if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
            if (ip.Equals(IPAddress.IPv6Loopback)) return true;
            if ((b[0] & 0xFE) == 0xFC) return true;
        }
        return false;
    }

    // ============================================================
    // HTTP layer with anti-crawler + retries + per-host throttling
    // ============================================================
    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = true,
            CookieContainer = Cookies
        };
        try { handler.SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13; } catch { }

        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(RequestTimeoutSeconds) };
        c.MaxResponseContentBufferSize = MaxBytesPerResponse;
        c.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
        c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        c.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip");
        c.DefaultRequestHeaders.AcceptEncoding.ParseAdd("deflate");
        c.DefaultRequestHeaders.AcceptEncoding.ParseAdd("br");
        c.DefaultRequestHeaders.Add("Upgrade-Insecure-Requests", "1");
        c.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "document");
        c.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "navigate");
        c.DefaultRequestHeaders.Add("Sec-Fetch-Site", "none");
        c.DefaultRequestHeaders.Add("Sec-Fetch-User", "?1");
        c.DefaultRequestHeaders.Add("DNT", "1");
        return c;
    }

    private static string PickUserAgent()
    {
        lock (Rng) return UserAgents[Rng.Next(UserAgents.Length)];
    }

    private static SemaphoreSlim GetHostLock(string host)
    {
        lock (HostLock)
        {
            if (!HostLocks.TryGetValue(host, out var s)) { s = new SemaphoreSlim(1, 1); HostLocks[host] = s; }
            return s;
        }
    }

    private static async Task ThrottleHostAsync(string host, CancellationToken ct)
    {
        var gate = GetHostLock(host);
        await gate.WaitAsync(ct);
        try
        {
            DateTime next;
            lock (HostLock) HostNextAllowed.TryGetValue(host, out next);
            var now = DateTime.UtcNow;
            if (next > now) await Task.Delay(next - now, ct);
            int j; lock (Rng) j = Rng.Next(MinDelayPerHostMs, MaxDelayPerHostMs);
            lock (HostLock) HostNextAllowed[host] = DateTime.UtcNow.AddMilliseconds(j);
        }
        finally { gate.Release(); }
    }

    private static async Task<HttpResponseMessage> SendWithRetriesAsync(Uri uri, Uri? referer, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            await ThrottleHostAsync(uri.Host, ct);
            var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.Clear();
            req.Headers.UserAgent.ParseAdd(PickUserAgent());
            req.Headers.Host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
            if (referer != null && !Uri.Equals(referer, uri))
            {
                try { req.Headers.Referrer = referer; } catch { }
                req.Headers.Remove("Sec-Fetch-Site");
                req.Headers.Add("Sec-Fetch-Site",
                    string.Equals(referer.Host, uri.Host, StringComparison.OrdinalIgnoreCase) ? "same-origin" : "cross-site");
            }
            HttpResponseMessage? resp = null;
            try
            {
                resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                int code = (int)resp.StatusCode;
                if (code == 429 || code == 503 || code == 403 || code >= 500)
                {
                    TimeSpan delay;
                    if (resp.Headers.RetryAfter?.Delta is TimeSpan d) delay = d;
                    else if (resp.Headers.RetryAfter?.Date is DateTimeOffset dt) delay = dt - DateTimeOffset.UtcNow;
                    else delay = TimeSpan.FromMilliseconds(Math.Min(8000, 500 * Math.Pow(2, attempt)));
                    if (delay < TimeSpan.Zero) delay = TimeSpan.FromSeconds(1);
                    resp.Dispose(); req.Dispose();
                    if (attempt == MaxRetries) throw new HttpRequestException($"HTTP {code} after {MaxRetries} attempts");
                    await Task.Delay(delay, ct);
                    continue;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    var code2 = (int)resp.StatusCode;
                    var reason = resp.ReasonPhrase;
                    resp.Dispose(); req.Dispose();
                    throw new HttpRequestException($"HTTP {code2} {reason}");
                }
                return resp;
            }
            catch (OperationCanceledException) { resp?.Dispose(); req.Dispose(); throw; }
            catch (Exception ex)
            {
                last = ex; resp?.Dispose(); req.Dispose();
                if (attempt == MaxRetries) throw;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(8000, 500 * Math.Pow(2, attempt))), ct);
            }
        }
        throw last ?? new HttpRequestException("Request failed");
    }

    private static async Task<string?> DownloadTextAsync(Uri uri, Uri? referer, CancellationToken ct)
    {
        using var resp = await SendWithRetriesAsync(uri, referer, ct);
        var ct2 = resp.Content.Headers.ContentType;
        var mediaType = ct2?.MediaType ?? "";
        if (!(mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
              || mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
              || mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
              || mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Unsupported content type: {mediaType}");
        if (resp.Content.Headers.ContentLength is long len && len > MaxBytesPerResponse)
            throw new InvalidOperationException($"Content too large: {len} bytes");

        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var limited = new MemoryStream();
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            total += read;
            if (total > MaxBytesPerResponse) throw new InvalidOperationException("Response exceeded size cap");
            limited.Write(buffer, 0, read);
        }
        var encoding = Encoding.UTF8;
        var charset = ct2?.CharSet;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try { encoding = Encoding.GetEncoding(charset.Trim('"')); } catch { }
        }
        return encoding.GetString(limited.ToArray());
    }

    // ============================================================
    // Downloader tab logic
    // ============================================================
    private void SetAllChecked(bool v)
    {
        _linksView.BeginUpdate();
        foreach (ListViewItem i in _linksView.Items) i.Checked = v;
        _linksView.EndUpdate();
    }

    private void ChooseOutputFolder()
    {
        using var dlg = new FolderBrowserDialog { SelectedPath = _outputDir, Description = "Select output folder" };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _outputDir = dlg.SelectedPath;
            _outputLabel.Text = "Output: " + _outputDir;
            _dlStatus.Text = "Output folder: " + _outputDir;
        }
    }

    private static void TryOpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private async Task FetchLinksAsync()
    {
        var input = _dlUrl.Text.Trim();
        if (!TryValidateUrl(input, out var uri, out var err))
        {
            MessageBox.Show(this, err, "Invalid URL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _linksView.Items.Clear();
        _dlCurrentPageUrl = uri!.ToString();
        _dlFetchBtn.Enabled = false;
        _dlStatus.Text = "Fetching...";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(RequestTimeoutSeconds * 2));
            var html = await DownloadTextAsync(uri!, null, cts.Token);
            if (html == null) { _dlStatus.Text = "No content."; return; }

            var (_, anchors) = HtmlToTextWithAnchors(html, uri!);
            var links = anchors
                .Select(a => a.url)
                .Where(u =>
                {
                    if (!TryValidateUrl(u, out var uu, out _)) return false;
                    if (_sameDomainOnly.Checked && uu != null && !string.Equals(uu.Host, uri!.Host, StringComparison.OrdinalIgnoreCase))
                        return false;
                    return true;
                })
                .Distinct()
                .Take((int)_maxLinks.Value == 0 ? int.MaxValue : (int)_maxLinks.Value)
                .ToList();

            _linksView.BeginUpdate();
            int i = 1;
            foreach (var u in links)
            {
                var it = new ListViewItem(i.ToString());
                it.SubItems.Add(u);
                it.SubItems.Add("Pending");
                it.Checked = true;
                _linksView.Items.Add(it);
                i++;
            }
            _linksView.EndUpdate();
            _dlStatus.Text = $"Found {links.Count} link(s).";
        }
        catch (Exception ex)
        {
            _dlStatus.Text = "Fetch failed: " + ex.Message;
        }
        finally
        {
            _dlFetchBtn.Enabled = true;
        }
    }

    private async Task DownloadSelectedAsync()
    {
        var items = _linksView.Items.Cast<ListViewItem>().Where(i => i.Checked).ToList();
        if (items.Count == 0 && !_includeSource.Checked)
        {
            MessageBox.Show(this, "Select at least one link.", "Nothing to do", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Directory.CreateDirectory(_outputDir);
        var sessionDir = Path.Combine(_outputDir, $"session_{DateTime.Now:yyyyMMdd_HHmmss}");
        Directory.CreateDirectory(sessionDir);

        _dlCts = new CancellationTokenSource();
        _dlDownloadBtn.Enabled = false;
        _dlFetchBtn.Enabled = false;
        _dlCancelBtn.Enabled = true;

        bool combine = _combineIntoOne.Checked;
        int total = items.Count + (_includeSource.Checked && _dlCurrentPageUrl != null ? 1 : 0);
        int done = 0;
        _progress.Minimum = 0;
        _progress.Maximum = Math.Max(1, total);
        _progress.Value = 0;

        // When combining, collect ordered results instead of writing per-file.
        var combined = combine ? new string?[total] : null;

        using var gate = new SemaphoreSlim((int)_maxConcurrent.Value);
        var tasks = new List<Task>();
        int idx = 0;
        if (_includeSource.Checked && _dlCurrentPageUrl != null)
        {
            int slot = idx++;
            tasks.Add(DownloadOneAsync(null, _dlCurrentPageUrl, sessionDir, gate, combined, slot, () =>
            {
                Interlocked.Increment(ref done);
                UpdateDlProgress(done, total);
            }, _dlCts.Token));
        }
        foreach (var it in items)
        {
            var url = it.SubItems[1].Text;
            SetItemStatus(it, "Queued");
            int slot = idx++;
            tasks.Add(DownloadOneAsync(it, url, sessionDir, gate, combined, slot, () =>
            {
                Interlocked.Increment(ref done);
                UpdateDlProgress(done, total);
            }, _dlCts.Token));
        }
        _dlStatus.Text = "Downloading...";
        try
        {
            await Task.WhenAll(tasks);
            if (combine && combined != null)
            {
                var combinedPath = Path.Combine(sessionDir, $"combined_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                var sep = Environment.NewLine + new string('=', 60) + Environment.NewLine;
                using var sw = new StreamWriter(combinedPath, append: false, Encoding.UTF8);
                bool first = true;
                foreach (var part in combined)
                {
                    if (string.IsNullOrEmpty(part)) continue;
                    if (!first) await sw.WriteAsync(sep);
                    await sw.WriteAsync(part);
                    first = false;
                }
                _dlStatus.Text = "Saved combined file: " + combinedPath;
            }
            else
            {
                _dlStatus.Text = "Saved to: " + sessionDir;
            }
        }
        catch (OperationCanceledException) { _dlStatus.Text = "Cancelled."; }
        catch (Exception ex) { _dlStatus.Text = "Error: " + ex.Message; }
        finally
        {
            _dlDownloadBtn.Enabled = true;
            _dlFetchBtn.Enabled = true;
            _dlCancelBtn.Enabled = false;
            _dlCts?.Dispose(); _dlCts = null;
        }
    }

    private void UpdateDlProgress(int done, int total)
    {
        if (InvokeRequired) { BeginInvoke(new Action<int, int>(UpdateDlProgress), done, total); return; }
        _progress.Value = Math.Min(done, _progress.Maximum);
        _dlStatus.Text = $"Downloaded {done}/{total}";
    }

    private void SetItemStatus(ListViewItem? i, string t)
    {
        if (i == null) return;
        if (InvokeRequired) { BeginInvoke(new Action<ListViewItem?, string>(SetItemStatus), i, t); return; }
        i.SubItems[2].Text = t;
    }

    private async Task DownloadOneAsync(ListViewItem? item, string url, string dir, SemaphoreSlim gate, string?[]? combined, int slot, Action onDone, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            SetItemStatus(item, "Downloading");
            if (!TryValidateUrl(url, out var uri, out var err)) { SetItemStatus(item, "Blocked: " + err); return; }

            string text;
            try
            {
                Uri? referer = null;
                if (!string.IsNullOrEmpty(_dlCurrentPageUrl) && Uri.TryCreate(_dlCurrentPageUrl, UriKind.Absolute, out var r))
                    referer = r;
                text = await DownloadTextAsync(uri!, referer, ct) ?? "";
            }
            catch (Exception ex) { SetItemStatus(item, "Failed"); _dlStatus.Text = $"Failed {url}: {ex.Message}"; return; }

            var plain = LooksLikeHtml(text) ? HtmlToText(text) : text;
            var header = $"Source: {uri}{Environment.NewLine}Retrieved: {DateTime.Now:O}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";

            if (combined != null)
            {
                combined[slot] = header + plain;
                SetItemStatus(item, "Saved");
                return;
            }

            var fileName = MakeSafeFileName(uri!) + ".txt";
            var path = Path.Combine(dir, fileName);
            int n = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(dir, Path.GetFileNameWithoutExtension(fileName) + $"_{n}.txt");
                n++;
            }
            await File.WriteAllTextAsync(path, header + plain, Encoding.UTF8, ct);
            SetItemStatus(item, "Saved");
        }
        finally { gate.Release(); onDone(); }
    }

    private static string MakeSafeFileName(Uri uri)
    {
        var host = uri.Host.Replace(':', '_');
        var path = uri.AbsolutePath.Trim('/');
        if (string.IsNullOrEmpty(path)) path = "index";
        var combined = host + "_" + path;
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(combined.Length);
        foreach (var ch in combined)
            sb.Append(Array.IndexOf(invalid, ch) >= 0 || ch == '/' || ch == '\\' ? '_' : ch);
        var name = sb.ToString();
        if (name.Length > 120) name = name.Substring(0, 120);
        return name;
    }
}
