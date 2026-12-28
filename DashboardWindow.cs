using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HomeDashboardPanel
{
    public class DashboardWindow : Window
    {
        private PanelConfig _config;
        private ThemePalette _theme;
        private string _themeId;
        private readonly Action _onOpenSettings;

        private string _activeTab = "overview"; // overview | stats | clients | logs
        private string _statsTab = "day";       // day | week | month | year | daily
        private int _statsDailyYear = 0;
        private bool _statsDailyOnlyIssues = false;
        private string _selectedDailyDate = null;
        private string _clientsFilter = "all";     // all | 5 | 24 | lan
        private string _clientsNodeFilter = "all"; // all | router | mesh1 | mesh2
        private string _logFilter = "all";         // all | errors | scenarios
        private bool _logsAutoRefresh = true;
        private bool _logsCleared = false;

        private Dictionary<string, object> _statusData;
        private Dictionary<string, object> _connData;
        private bool _connLoading = false;
        private Dictionary<string, object> _statsData;
        private bool _statsLoading = false;
        private Dictionary<string, object> _dailyData;
        private bool _dailyLoading = false;
        private Dictionary<string, Dictionary<string, object>> _dailyDateCache = new Dictionary<string, Dictionary<string, object>>();
        private bool _dailyDateLoading = false;
        private List<Dictionary<string, object>> _clientsList;
        private bool _clientsLoading = false;
        private List<string> _logsList;
        private bool _logsLoading = false;

        private string _lastError = "";
        private string _lastUpdated = "";
        private int _statusInFlight = 0;
        private int _logsInFlight = 0;

        private DispatcherTimer _pollTimer;
        private ScrollViewer _mainScroll;
        private Border _tabHostBorder;
        private TextBlock _lblHeaderTitle;
        private TextBlock _lblHeaderUptime;
        private TextBlock _lblFooterStatus;
        private Border _rootBorder;

        // Meta labels (populated dynamically from router API)
        private string _homeName = "Умный дом";
        private string _stationName = "АКБ";
        private string _isp1Name = "WAN 1";
        private string _isp2Name = "WAN 2";
        private string _lteName = "LTE";
        private string _routerWifiName = "Wi-Fi роутера";
        private string _mesh1Name = "Узел 1";
        private string _mesh2Name = "Узел 2";

        private static readonly string[] MonShortRu = new[] { "", "Янв", "Фев", "Мар", "Апр", "Май", "Июн", "Июл", "Авг", "Сен", "Окт", "Ноя", "Дек" };

        private static SolidColorBrush B(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        public DashboardWindow(PanelConfig config, string themeId, Action onOpenSettings)
        {
            _config = config ?? new PanelConfig();
            _themeId = ThemeManager.NormalizeId(themeId);
            _theme = ThemeManager.Resolve(_themeId, false);
            _onOpenSettings = onOpenSettings;

            _homeName = string.IsNullOrEmpty(_config.HomeName) ? "Умный дом" : _config.HomeName;
            _stationName = string.IsNullOrEmpty(_config.StationName) ? "АКБ" : _config.StationName;
            _isp1Name = string.IsNullOrEmpty(_config.Isp1Name) ? "WAN 1" : _config.Isp1Name;
            _isp2Name = string.IsNullOrEmpty(_config.Isp2Name) ? "WAN 2" : _config.Isp2Name;
            _lteName = string.IsNullOrEmpty(_config.LteName) ? "LTE" : _config.LteName;

            Title = "Дашборд — " + _homeName;
            Width = 800;
            Height = Math.Min(780, Math.Max(560, SystemParameters.WorkArea.Height - 50));
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Topmost = false;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            var appIcon = Native.CreateAppWindowIcon();
            if (appIcon != null) Icon = appIcon;

            BuildShell();

            SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                Native.ApplyWin11AcrylicGlass(hwnd, _theme.IsLight, true, _theme.DwmBorderColor);
                var src = HwndSource.FromHwnd(hwnd);
                if (src != null)
                {
                    src.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if ((msg == Native.WM_SETTINGCHANGE || msg == Native.WM_DWMCOLORIZATIONCOLORCHANGED)
                            && _themeId == "system")
                        {
                            Dispatcher.BeginInvoke(new Action(() => ApplyTheme(_themeId)));
                        }
                        return IntPtr.Zero;
                    });
                }
            };

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) Close();
            };

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _pollTimer.Tick += (s, e) =>
            {
                if (_activeTab == "overview") FetchStatusAsync();
                else if (_activeTab == "logs" && _logsAutoRefresh) FetchLogsAsync(false);
            };
            _pollTimer.Start();

            Closed += (s, e) =>
            {
                if (_pollTimer != null) _pollTimer.Stop();
            };

            FetchStatusAsync();
        }

        public void UpdateConfigAndTheme(PanelConfig config, string themeId)
        {
            if (config != null) _config = config;
            ApplyTheme(themeId);
        }

        public void ApplyTheme(string themeId)
        {
            _themeId = ThemeManager.NormalizeId(themeId);
            _theme = ThemeManager.Resolve(_themeId, false);
            double prevScroll = _mainScroll != null ? _mainScroll.VerticalOffset : 0;
            BuildShell();
            if (_mainScroll != null && prevScroll > 0) _mainScroll.ScrollToVerticalOffset(prevScroll);
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                Native.UpdateWin11GlassTheme(hwnd, _theme.IsLight, _theme.DwmBorderColor);
        }

        private void BuildShell()
        {
            var t = _theme;
            var fgMain = B(t.FgMain);
            var fgMuted = B(t.FgMuted);

            _rootBorder = new Border { Background = B(t.SettingsGlassBg) };
            var rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Title bar
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Tabs
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Body
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer

            // === 1. TITLE BAR ===
            var titleBar = new Grid { Height = 46, Background = Brushes.Transparent };
            titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleBar.MouseLeftButtonDown += (s, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed) { try { DragMove(); } catch { } }
            };

            var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
            if (Icon != null)
            {
                var img = new Image { Source = Icon, Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                titleLeft.Children.Add(img);
            }
            _lblHeaderTitle = new TextBlock
            {
                Text = _homeName,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = fgMain,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleLeft.Children.Add(_lblHeaderTitle);

            string upText = _statusData != null ? JStr(_statusData, "uptime", "") : "";
            _lblHeaderUptime = new TextBlock
            {
                Text = string.IsNullOrEmpty(upText) ? "" : ("·  Uptime " + upText),
                FontSize = 11.5,
                Foreground = fgMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 1, 0, 0)
            };
            titleLeft.Children.Add(_lblHeaderUptime);

            var titleRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            var btnRefreshTop = MakeCaptionIconBtn("\uE72C", "Обновить", fgMain, t.FooterHover, () => RefreshActiveTab());
            titleRight.Children.Add(btnRefreshTop);
            if (_onOpenSettings != null)
            {
                var btnGearTop = MakeCaptionIconBtn("\uE713", "Настройки панели", fgMain, t.FooterHover, () => _onOpenSettings());
                titleRight.Children.Add(btnGearTop);
            }
            var closeGlyph = new TextBlock
            {
                Text = "\uE8BB",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = fgMain,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var btnClose = new Border { Width = 46, Height = 34, Background = B("#00FFFFFF"), Cursor = Cursors.Hand, ToolTip = "Закрыть (Esc)", Child = closeGlyph };
            btnClose.MouseEnter += (s, e) => { btnClose.Background = B("#C42B1C"); closeGlyph.Foreground = Brushes.White; };
            btnClose.MouseLeave += (s, e) => { btnClose.Background = B("#00FFFFFF"); closeGlyph.Foreground = fgMain; };
            btnClose.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            btnClose.MouseLeftButtonUp += (s, e) => { e.Handled = true; Close(); };
            titleRight.Children.Add(btnClose);

            Grid.SetColumn(titleLeft, 0);
            Grid.SetColumn(titleRight, 1);
            titleBar.Children.Add(titleLeft);
            titleBar.Children.Add(titleRight);
            Grid.SetRow(titleBar, 0);
            rootGrid.Children.Add(titleBar);

            // === 2. TOP TAB BAR ===
            var tabWrap = new Border
            {
                Padding = new Thickness(18, 2, 18, 10),
                BorderBrush = B(t.SeparatorBg),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            var tabStack = new StackPanel { Orientation = Orientation.Horizontal };
            int clientCnt = -1;
            if (_statusData != null)
            {
                int rc = JInt(_statusData, "router_clients", 0);
                int m1c = JInt(_statusData, "mesh1_clients", 0);
                int m2c = JInt(_statusData, "mesh2_clients", 0);
                clientCnt = rc + m1c + m2c;
            }
            if (_clientsList != null && _clientsList.Count > 0) clientCnt = _clientsList.Count;
            string clientsTabTitle = clientCnt >= 0 ? ("Устройства (" + clientCnt + ")") : "Устройства";

            tabStack.Children.Add(MakeTabPill("overview", "\uE80F", "Обзор"));
            tabStack.Children.Add(MakeTabPill("stats", "\uE9D9", "Статистика"));
            tabStack.Children.Add(MakeTabPill("clients", "\uE701", clientsTabTitle));
            tabStack.Children.Add(MakeTabPill("logs", "\uE7BA", "Журнал"));
            tabWrap.Child = tabStack;
            Grid.SetRow(tabWrap, 1);
            rootGrid.Children.Add(tabWrap);

            // === 3. MAIN SCROLLABLE BODY ===
            _tabHostBorder = new Border { Padding = new Thickness(18, 12, 18, 14) };
            _mainScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _tabHostBorder
            };
            _mainScroll.Resources[typeof(ScrollBar)] = CreateFluentScrollBarStyle(t.IsLight);
            Grid.SetRow(_mainScroll, 2);
            rootGrid.Children.Add(_mainScroll);

            // === 4. FOOTER STATUS BAR ===
            var footerBar = new Border
            {
                Height = 46,
                Background = B(t.FooterBg),
                BorderBrush = B(t.FooterBorder),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(18, 0, 18, 0)
            };
            var footGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            footGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _lblFooterStatus = new TextBlock
            {
                Text = BuildFooterStatusText(),
                FontSize = 11.5,
                Foreground = string.IsNullOrEmpty(_lastError) ? fgMuted : B(t.SemRed),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var btnFooterClose = MakeBtn("", "Закрыть", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, () => Close());
            btnFooterClose.Height = 30;
            btnFooterClose.MinWidth = 84;

            Grid.SetColumn(_lblFooterStatus, 0);
            Grid.SetColumn(btnFooterClose, 1);
            footGrid.Children.Add(_lblFooterStatus);
            footGrid.Children.Add(btnFooterClose);
            footerBar.Child = footGrid;
            Grid.SetRow(footerBar, 3);
            rootGrid.Children.Add(footerBar);

            _rootBorder.Child = rootGrid;
            Content = _rootBorder;

            RenderActiveTab();
        }

        private string BuildFooterStatusText()
        {
            if (!string.IsNullOrEmpty(_lastError)) return _lastError;
            if (!string.IsNullOrEmpty(_lastUpdated))
                return "Обновлено в " + _lastUpdated + " · автообновление 5с";
            return "Загрузка данных с роутера...";
        }

        private Border MakeCaptionIconBtn(string glyph, string tooltip, Brush fg, string hoverHex, Action onClick)
        {
            var tb = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 12,
                Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var b = new Border { Width = 38, Height = 34, Background = B("#00FFFFFF"), Cursor = Cursors.Hand, ToolTip = tooltip, Child = tb };
            b.MouseEnter += (s, e) => b.Background = B(hoverHex);
            b.MouseLeave += (s, e) => b.Background = B("#00FFFFFF");
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private Border MakeTabPill(string tabId, string glyph, string label)
        {
            var t = _theme;
            bool isSel = (_activeTab == tabId);
            var normalBg = isSel ? B(t.AccentSoftBgHex) : B("#00FFFFFF");
            var hoverBg = isSel ? B(t.AccentSoftBgHex) : B(t.FooterHover);
            var borderBrush = isSel ? B(t.AccentHex) : B("#00FFFFFF");

            var b = new Border
            {
                Background = normalBg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand
            };
            b.MouseEnter += (s, e) => b.Background = hoverBg;
            b.MouseLeave += (s, e) => b.Background = normalBg;
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (tabId == "clients") _clientsNodeFilter = "all"; SwitchTab(tabId); };

            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 12.5,
                Foreground = isSel ? B(t.AccentHex) : B(t.FgMuted),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });
            sp.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isSel ? B(t.FgMain) : B(t.FgSecondary),
                VerticalAlignment = VerticalAlignment.Center
            });
            b.Child = sp;
            return b;
        }

        private void SwitchTab(string tabId)
        {
            if (_activeTab == tabId) return;
            _activeTab = tabId;
            BuildShell();
            if (_mainScroll != null) _mainScroll.ScrollToTop();
            if (tabId == "overview") FetchStatusAsync();
            else if (tabId == "stats")
            {
                if (_statsTab == "daily") { if (_dailyData == null) FetchDailyStatsAsync(_statsDailyYear); }
                else if (_statsData == null) FetchStatsAsync();
            }
            else if (tabId == "clients") FetchClientsAsync();
            else if (tabId == "logs") FetchLogsAsync(true);
        }

        private void RefreshActiveTab()
        {
            if (_activeTab == "overview") FetchStatusAsync();
            else if (_activeTab == "stats")
            {
                _dailyDateCache.Clear();
                if (_statsTab == "daily") FetchDailyStatsAsync(_statsDailyYear);
                else FetchStatsAsync();
            }
            else if (_activeTab == "clients") FetchClientsAsync();
            else if (_activeTab == "logs") FetchLogsAsync(true);
        }

        private void RenderActiveTab()
        {
            if (_tabHostBorder == null) return;
            if (_activeTab == "overview") _tabHostBorder.Child = BuildOverviewTab();
            else if (_activeTab == "stats") _tabHostBorder.Child = BuildStatsTab();
            else if (_activeTab == "clients") _tabHostBorder.Child = BuildClientsTab();
            else if (_activeTab == "logs") _tabHostBorder.Child = BuildLogsTab();
        }

        // ============================================================
        // API HELPERS
        // ============================================================
        private string FetchApi(string query, int timeoutMs)
        {
            string baseUrl = _config != null ? _config.GetBaseUrl() : "http://192.168.1.1";
            string token = _config != null ? (_config.Token ?? "").Trim() : "";
            string url = baseUrl + "/cgi-bin/api" + (string.IsNullOrEmpty(query) ? "" : ("?" + query));

            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.Proxy = null;
            req.KeepAlive = false;
            req.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
            if (!string.IsNullOrEmpty(token))
                req.Headers.Add("Cookie", "panel_token=" + token);

            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private void FetchStatusAsync()
        {
            if (Interlocked.CompareExchange(ref _statusInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Dictionary<string, object> parsed = null;
                string err = "";
                try
                {
                    string json = FetchApi("", 10000);
                    var ser = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    parsed = ser.Deserialize<Dictionary<string, object>>(json);
                }
                catch (Exception ex) { err = "Ошибка связи: " + ex.Message; }
                finally { Interlocked.Exchange(ref _statusInFlight, 0); }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (parsed != null)
                    {
                        _statusData = parsed;
                        _lastError = "";
                        _lastUpdated = DateTime.Now.ToString("HH:mm:ss");
                        SyncMetaFromDict(JDict(parsed, "meta"));
                        Title = "Дашборд — " + _homeName;
                        if (_lblHeaderTitle != null) _lblHeaderTitle.Text = _homeName;
                        string up = JStr(parsed, "uptime", "");
                        if (_lblHeaderUptime != null) _lblHeaderUptime.Text = string.IsNullOrEmpty(up) ? "" : ("·  Uptime " + up);
                        if (_lblFooterStatus != null)
                        {
                            _lblFooterStatus.Text = BuildFooterStatusText();
                            _lblFooterStatus.Foreground = B(_theme.FgMuted);
                        }
                        if (_activeTab == "overview")
                        {
                            double prev = _mainScroll != null ? _mainScroll.VerticalOffset : 0;
                            BuildShell();
                            if (_mainScroll != null && prev > 0) _mainScroll.ScrollToVerticalOffset(prev);
                        }
                    }
                    else if (!string.IsNullOrEmpty(err))
                    {
                        _lastError = err;
                        if (_lblFooterStatus != null)
                        {
                            _lblFooterStatus.Text = err;
                            _lblFooterStatus.Foreground = B(_theme.SemRed);
                        }
                    }
                }));
            });
        }

        private void RunConnectivityCheckAsync()
        {
            if (_connLoading) return;
            _connLoading = true;
            RenderActiveTab();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Dictionary<string, object> parsed = null;
                try
                {
                    string json = FetchApi("action=check_connectivity", 14000);
                    var ser = new JavaScriptSerializer();
                    parsed = ser.Deserialize<Dictionary<string, object>>(json);
                }
                catch { }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _connLoading = false;
                    if (parsed != null) _connData = JDict(parsed, "targets");
                    if (_activeTab == "overview") RenderActiveTab();
                }));
            });
        }

        private void FetchStatsAsync()
        {
            if (_statsLoading) return;
            _statsLoading = true;
            if (_activeTab == "stats") RenderActiveTab();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Dictionary<string, object> parsed = null;
                string err = "";
                try
                {
                    string json = FetchApi("action=get_stats", 15000);
                    var ser = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    var root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root != null) parsed = JDict(root, "stats");
                }
                catch (Exception ex) { err = "Ошибка статистики: " + ex.Message; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _statsLoading = false;
                    if (parsed != null) { _statsData = parsed; _lastError = ""; }
                    else if (!string.IsNullOrEmpty(err)) _lastError = err;
                    if (_lblFooterStatus != null) _lblFooterStatus.Text = BuildFooterStatusText();
                    if (_activeTab == "stats") RenderActiveTab();
                }));
            });
        }

        private void FetchDailyStatsAsync(int year)
        {
            if (_dailyLoading) return;
            _dailyLoading = true;
            if (_activeTab == "stats") RenderActiveTab();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Dictionary<string, object> parsed = null;
                string err = "";
                try
                {
                    string q = year > 2000 ? ("action=get_stats_daily&year=" + year) : "action=get_stats_daily";
                    string json = FetchApi(q, 15000);
                    var ser = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    var root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root != null) parsed = JDict(root, "daily");
                }
                catch (Exception ex) { err = "Ошибка календаря: " + ex.Message; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _dailyLoading = false;
                    if (parsed != null)
                    {
                        _dailyData = parsed;
                        int y = JInt(parsed, "year", 0);
                        if (y > 2000) _statsDailyYear = y;
                        _lastError = "";
                    }
                    else if (!string.IsNullOrEmpty(err)) _lastError = err;
                    if (_activeTab == "stats") RenderActiveTab();
                }));
            });
        }

        private void SelectDailyDateAsync(string dateStr)
        {
            _selectedDailyDate = dateStr;
            if (_dailyDateCache.ContainsKey(dateStr))
            {
                RenderActiveTab();
                return;
            }
            _dailyDateLoading = true;
            RenderActiveTab();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Dictionary<string, object> dayObj = null;
                try
                {
                    string json = FetchApi("action=get_stats_date&date=" + Uri.EscapeDataString(dateStr), 12000);
                    var ser = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    var root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root != null) dayObj = JDict(root, "day");
                }
                catch { }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _dailyDateLoading = false;
                    if (dayObj != null) _dailyDateCache[dateStr] = dayObj;
                    if (_activeTab == "stats" && _statsTab == "daily") RenderActiveTab();
                }));
            });
        }

        private void FetchClientsAsync()
        {
            if (_clientsLoading) return;
            _clientsLoading = true;
            if (_activeTab == "clients") RenderActiveTab();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var list = new List<Dictionary<string, object>>();
                string err = "";
                try
                {
                    string json = FetchApi("action=get_wifi_clients", 10000);
                    var ser = new JavaScriptSerializer();
                    var root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root != null && root.ContainsKey("clients") && root["clients"] is IEnumerable)
                    {
                        foreach (var item in (IEnumerable)root["clients"])
                        {
                            var d = item as Dictionary<string, object>;
                            if (d != null) list.Add(d);
                        }
                    }
                }
                catch (Exception ex) { err = "Ошибка клиентов Wi-Fi: " + ex.Message; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _clientsLoading = false;
                    if (string.IsNullOrEmpty(err)) { _clientsList = list; _lastError = ""; }
                    else _lastError = err;
                    if (_activeTab == "clients") BuildShell();
                }));
            });
        }

        private void FetchLogsAsync(bool showLoading)
        {
            if (Interlocked.CompareExchange(ref _logsInFlight, 1, 0) != 0) return;
            if (showLoading) { _logsLoading = true; if (_activeTab == "logs") RenderActiveTab(); }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var list = new List<string>();
                string err = "";
                try
                {
                    string json = FetchApi("action=get_logs", 10000);
                    var ser = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    var root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root != null && root.ContainsKey("logs") && root["logs"] is IEnumerable)
                    {
                        foreach (var item in (IEnumerable)root["logs"])
                        {
                            if (item != null) list.Add(Convert.ToString(item));
                        }
                    }
                }
                catch (Exception ex) { err = "Ошибка журнала: " + ex.Message; }
                finally { Interlocked.Exchange(ref _logsInFlight, 0); }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _logsLoading = false;
                    if (string.IsNullOrEmpty(err))
                    {
                        _logsCleared = false;
                        _logsList = list;
                        _lastUpdated = DateTime.Now.ToString("HH:mm:ss");
                        _lastError = "";
                    }
                    else _lastError = err;
                    if (_lblFooterStatus != null) _lblFooterStatus.Text = BuildFooterStatusText();
                    if (_activeTab == "logs")
                    {
                        bool nearBottom = _mainScroll != null && (_mainScroll.ScrollableHeight - _mainScroll.VerticalOffset) < 50;
                        RenderActiveTab();
                        if ((nearBottom || showLoading) && _mainScroll != null)
                            _mainScroll.ScrollToEnd();
                    }
                }));
            });
        }

        private void SyncMetaFromDict(Dictionary<string, object> meta)
        {
            if (meta == null) return;
            string s;
            s = JStr(meta, "home_name", ""); if (!string.IsNullOrEmpty(s)) _homeName = s;
            s = JStr(meta, "station_name", ""); if (!string.IsNullOrEmpty(s)) _stationName = s;
            s = JStr(meta, "isp1_name", ""); if (!string.IsNullOrEmpty(s)) _isp1Name = s;
            s = JStr(meta, "isp2_name", ""); if (!string.IsNullOrEmpty(s)) _isp2Name = s;
            s = JStr(meta, "lte_name", ""); if (!string.IsNullOrEmpty(s)) _lteName = s;
            s = JStr(meta, "router_wifi_name", ""); if (!string.IsNullOrEmpty(s)) _routerWifiName = s;
            s = JStr(meta, "mesh1_name", ""); if (!string.IsNullOrEmpty(s)) _mesh1Name = s;
            s = JStr(meta, "mesh2_name", ""); if (!string.IsNullOrEmpty(s)) _mesh2Name = s;
        }

        // ============================================================
        // TAB 1: OVERVIEW
        // ============================================================
        private UIElement BuildOverviewTab()
        {
            var t = _theme;
            var stack = new StackPanel();

            if (_statusData == null)
            {
                stack.Children.Add(MakePlaceholderCard("Загрузка данных с роутера..."));
                return stack;
            }

            var d = _statusData;
            string sc = JStr(d, "scenario", "0");
            string wan = JStr(d, "wan", "offline");
            int wanPing = JInt(d, "wan_ping", 0);
            string wwan = JStr(d, "wwan", "offline");
            int wwanPing = JInt(d, "wwan_ping", 0);
            string wanActive = JStr(d, "wan_active", "");
            string wanMode = JStr(d, "wan_mode", "fb");
            string wan0State = JStr(d, "wan0_state", "unknown");
            string wan0Ip = JStr(d, "wan0_ip", "");
            string wan1State = JStr(d, "wan1_state", "unknown");
            string wan1Ip = JStr(d, "wan1_ip", "");

            // 1. Scenario Banner
            string scText;
            string scBadgeText;
            string scColor;
            if (sc == "1")
            {
                if (wanActive == "isp1") { scText = "Сценарий 1: WAN · " + _isp1Name + " (Wi-Fi 6 HE80)"; scBadgeText = _isp1Name; scColor = t.SemGreen; }
                else if (wanActive == "isp2") { scText = "Сценарий 1: WAN · " + _isp2Name + " резерв (Wi-Fi 6 HE80)"; scBadgeText = _isp2Name; scColor = t.SemAmber; }
                else { scText = "Сценарий 1: WAN активен (Wi-Fi 6 HE80)"; scBadgeText = "Основной"; scColor = t.SemGreen; }
            }
            else if (sc == "2")
            {
                scText = "Сценарий 2: Резерв " + _lteName;
                scBadgeText = _lteName + " Failover";
                scColor = t.SemAmber;
            }
            else
            {
                scText = "Сценарий 3: Полный офлайн (поиск сети)";
                scBadgeText = "Офлайн";
                scColor = t.SemRed;
            }

            var bannerGrid = new Grid();
            bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bLeft = new StackPanel();
            bLeft.Children.Add(new TextBlock { Text = "ТЕКУЩИЙ СЦЕНАРИЙ АВТОМАТИКИ", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMuted) });
            bLeft.Children.Add(new TextBlock { Text = scText, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain), Margin = new Thickness(0, 3, 0, 0) });
            var bPill = MakeStatusPill(scBadgeText, scColor);
            Grid.SetColumn(bLeft, 0);
            Grid.SetColumn(bPill, 1);
            bannerGrid.Children.Add(bLeft);
            bannerGrid.Children.Add(bPill);
            stack.Children.Add(MakeCard(bannerGrid, new Thickness(0, 0, 0, 12)));

            // 2. Internet & Dual WAN + Connectivity Check (2 columns)
            stack.Children.Add(MakeSectionLabel("ИНТЕРНЕТ-КАНАЛЫ И DUAL WAN"));
            var netGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            netGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            netGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            netGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left: Ethernet WAN + ISP1 / ISP2
            var wanStack = new StackPanel();
            var wanTop = new Grid();
            wanTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            wanTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var wanTitleSp = new StackPanel();
            wanTitleSp.Children.Add(new TextBlock { Text = "Ethernet WAN", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain) });
            string modeSub = wanMode == "lb" ? "Балансировка" : (wanMode == "fb" ? "Резервирование (Failover)" : "Dual WAN");
            wanTitleSp.Children.Add(new TextBlock { Text = modeSub + (wan == "online" && wanPing > 0 ? (" · " + wanPing + " ms") : ""), FontSize = 11, Foreground = B(t.FgMuted), Margin = new Thickness(0, 1, 0, 0) });
            var wanBadge = MakeStatusPill(wan == "online" ? "ONLINE" : "OFFLINE", wan == "online" ? t.SemGreen : t.SemRed);
            Grid.SetColumn(wanTitleSp, 0); Grid.SetColumn(wanBadge, 1);
            wanTop.Children.Add(wanTitleSp); wanTop.Children.Add(wanBadge);
            wanStack.Children.Add(wanTop);

            wanStack.Children.Add(new Border { Height = 1, Background = B(t.CardBorder), Margin = new Thickness(0, 9, 0, 8) });
            wanStack.Children.Add(BuildProviderMiniRow(_isp1Name, "Основной", wanActive == "isp1", true, wan0State, wan0Ip));
            wanStack.Children.Add(BuildProviderMiniRow(_isp2Name, "Резервный", wanActive == "isp2", false, wan1State, wan1Ip));

            var wanCard = MakeCard(wanStack, new Thickness(0));
            Grid.SetColumn(wanCard, 0);
            netGrid.Children.Add(wanCard);

            // Right column: 2 separate cards (LTE top + Connectivity Check bottom)
            var rightNetGrid = new Grid();
            rightNetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightNetGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            rightNetGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var lteTop = new Grid();
            lteTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lteTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lteTitleSp = new StackPanel();
            lteTitleSp.Children.Add(new TextBlock { Text = _lteName + " (wwan)", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain) });
            lteTitleSp.Children.Add(new TextBlock { Text = wwan == "online" && wwanPing > 0 ? ("Пинг: " + wwanPing + " ms") : "Мобильный резерв", FontSize = 11, Foreground = B(t.FgMuted), Margin = new Thickness(0, 1, 0, 0) });
            var lteBadge = MakeStatusPill(wwan == "online" ? "ONLINE" : "OFFLINE", wwan == "online" ? t.SemGreen : t.FgMuted);
            Grid.SetColumn(lteTitleSp, 0); Grid.SetColumn(lteBadge, 1);
            lteTop.Children.Add(lteTitleSp); lteTop.Children.Add(lteBadge);
            var lteCard = MakeCard(lteTop, new Thickness(0));
            lteCard.Padding = new Thickness(14, 10, 14, 10);
            Grid.SetRow(lteCard, 0);
            rightNetGrid.Children.Add(lteCard);

            var connStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var connHeader = new Grid();
            connHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            connHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            connHeader.Children.Add(new TextBlock { Text = "Проверка связности", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain), VerticalAlignment = VerticalAlignment.Center });
            var btnConn = MakeBtn("\uE774", _connLoading ? "Замер..." : "Проверить", t.CtrlBg, t.CtrlHover, t.CtrlBorder, B(t.FgMain), () => RunConnectivityCheckAsync());
            btnConn.Height = 26;
            Grid.SetColumn(btnConn, 1);
            connHeader.Children.Add(btnConn);
            connStack.Children.Add(connHeader);

            var connResGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            connResGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            connResGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            connResGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddConnMiniItem(connResGrid, 0, "YouTube", _connData != null ? JDict(_connData, "youtube") : null);
            AddConnMiniItem(connResGrid, 1, "Yandex", _connData != null ? JDict(_connData, "yandex") : null);
            AddConnMiniItem(connResGrid, 2, "Telegram", _connData != null ? JDict(_connData, "telegram") : null);
            connStack.Children.Add(connResGrid);

            var connCard = MakeCard(connStack, new Thickness(0));
            connCard.Padding = new Thickness(14, 10, 14, 10);
            Grid.SetRow(connCard, 2);
            rightNetGrid.Children.Add(connCard);

            Grid.SetColumn(rightNetGrid, 2);
            netGrid.Children.Add(rightNetGrid);
            stack.Children.Add(netGrid);

            // 3. Power Station & Grid 220V (2x2 grid)
            var pwr = JDict(d, "power");
            int serverTime = JInt(d, "server_time", 0);
            bool pwrOnline = pwr != null && JBool(pwr, "online", false);
            int pwrUpdatedAt = pwr != null ? JInt(pwr, "updated_at", 0) : 0;
            if (pwrOnline && serverTime > 0 && pwrUpdatedAt > 0 && (serverTime - pwrUpdatedAt) > 150) pwrOnline = false;

            int pollMs = pwr != null ? JInt(pwr, "poll_ms", 0) : 0;
            int pollFails = pwr != null ? JInt(pwr, "poll_fails", 0) : 0;
            int pollIntervalS = pwr != null ? JInt(pwr, "poll_interval_s", 0) : 0;

            var pwrHeader = new Grid { Margin = new Thickness(2, 2, 2, 7) };
            pwrHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pwrHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pwrHeader.Children.Add(new TextBlock
            {
                Text = "ЭЛЕКТРОПИТАНИЕ И " + _stationName.ToUpperInvariant(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B(t.FgMuted),
                VerticalAlignment = VerticalAlignment.Center
            });
            if (pwrOnline && (pollMs > 0 || pollIntervalS > 0))
            {
                string mbTxt = "Modbus: " + (pollMs > 0 ? (pollMs + " мс") : "OK");
                if (pollIntervalS > 0) mbTxt += " · опрос " + pollIntervalS + "с";
                if (pollFails > 0) mbTxt += " · сбоев " + pollFails;
                var mbTb = new TextBlock
                {
                    Text = mbTxt,
                    FontSize = 10.5,
                    Foreground = B(pollFails > 0 ? t.SemAmber : t.FgMuted),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(mbTb, 1);
                pwrHeader.Children.Add(mbTb);
            }
            stack.Children.Add(pwrHeader);

            if (!pwrOnline)
            {
                stack.Children.Add(MakePlaceholderCard("Станция " + _stationName + " сейчас не в сети (нет свежих данных)."));
            }
            else
            {
                var pwrGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
                pwrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                pwrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                pwrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                pwrGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                pwrGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
                pwrGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                int soc = Math.Max(0, Math.Min(100, JInt(pwr, "soc", 0)));
                int soh = JInt(pwr, "soh", 0);
                int batStatus = JInt(pwr, "bat_status", 0);
                int batW = JInt(pwr, "bat_w", 0);
                double batV = JDbl(pwr, "bat_v", 0);
                double batA = JDbl(pwr, "bat_a", 0);
                int estMin = JInt(pwr, "est_min", 0);
                bool gridPresent = JBool(pwr, "grid_present", false);
                double gridV = JDbl(pwr, "grid_v", 0);
                double gridA = JDbl(pwr, "grid_a", 0);
                double gridHz = JDbl(pwr, "grid_hz", 0);
                int gridW = JInt(pwr, "grid_w", 0);
                double gridKwh = JDbl(pwr, "grid_kwh", 0);
                int acOutW = JInt(pwr, "ac_out_w", 0);
                int invW = JInt(pwr, "inv_w", 0);
                double acV = JDbl(pwr, "ac_v", 0);
                double acA = JDbl(pwr, "ac_a", 0);
                double acKwh = JDbl(pwr, "ac_kwh", 0);
                int pvW = JInt(pwr, "pv_w", 0);
                bool hasBatTemp = pwr.ContainsKey("bat_temp_c") && pwr["bat_temp_c"] != null;
                int batTempC = hasBatTemp ? JInt(pwr, "bat_temp_c", 0) : 0;
                int batCycles = JInt(pwr, "bat_cycles", 0);

                bool pwrStuck = JBool(pwr, "stuck", false);
                string socColor = soc <= 20 ? t.SemRed : (soc <= 45 ? t.SemAmber : t.SemGreen);
                string batLabel = pwrStuck ? "ЗАВИСАНИЕ" : (batStatus == 1 ? "ЗАРЯДКА" : (batStatus == 2 ? "РАЗРЯДКА" : "ОЖИДАНИЕ"));
                string batBadgeCol = pwrStuck ? t.SemRed : (batStatus == 1 ? t.SemGreen : (batStatus == 2 ? (soc <= 20 ? t.SemRed : t.SemAmber) : t.SemGreen));
                string estStr = estMin > 0 ? (batStatus == 1 ? ("до 100%: " + FormatEstMin(estMin)) : FormatEstMin(estMin)) : "";

                string batSub = soh > 0 ? ("Здоровье (SoH): " + soh + "%") : "Состояние батареи";
                if (batCycles > 0)
                    batSub = soh > 0 ? (batSub + " · " + batCycles + " цикл.") : ("Циклов: " + batCycles);
                string batBottom = string.Format(CultureInfo.InvariantCulture, "{0:0.00} В · {1:0.0} А", batV, batA);
                if (hasBatTemp) batBottom += " · " + batTempC + " °C";

                // Card A: Battery
                var cBat = MakeMetricCard(
                    "Аккумулятор · " + _stationName,
                    batSub,
                    batLabel, batBadgeCol,
                    soc + "%", socColor,
                    batW + " Вт" + (string.IsNullOrEmpty(estStr) ? "" : (" · " + estStr)),
                    batBottom,
                    soc / 100.0, socColor);
                Grid.SetRow(cBat, 0); Grid.SetColumn(cBat, 0); pwrGrid.Children.Add(cBat);

                // Card B: External Grid 220V
                var cGrid = MakeMetricCard(
                    "Внешняя сеть 220В",
                    "Входной канал (Grid)",
                    gridPresent ? "ЕСТЬ 220В" : "НЕТ 220В",
                    gridPresent ? t.SemGreen : t.SemRed,
                    gridW + " Вт", gridPresent ? t.FgMain : t.SemRed,
                    string.Format(CultureInfo.InvariantCulture, "{0:0.0} Гц", gridHz),
                    string.Format(CultureInfo.InvariantCulture, "{0:0.0} В · {1:0.0} А · Всего: {2:0.0} кВт·ч", gridV, gridA, gridKwh),
                    -1, null);
                Grid.SetRow(cGrid, 0); Grid.SetColumn(cGrid, 2); pwrGrid.Children.Add(cGrid);

                // Card C: AC Load
                bool acOn = acV > 50 || acOutW > 0;
                var cAc = MakeMetricCard(
                    "Нагрузка AC",
                    "Инвертор: " + invW + " Вт",
                    acOn ? "ВКЛ" : "ВЫКЛ",
                    acOn ? t.SemGreen : t.FgMuted,
                    acOutW + " Вт", t.FgMain,
                    string.Format(CultureInfo.InvariantCulture, "{0:0.0} В", acV),
                    string.Format(CultureInfo.InvariantCulture, "Ток: {0:0.0} А · Всего: {1:0.0} кВт·ч", acA, acKwh),
                    -1, null);
                Grid.SetRow(cAc, 2); Grid.SetColumn(cAc, 0); pwrGrid.Children.Add(cAc);

                // Card D: PV + Today quick summary
                var stToday = JDict(d, "stats_today");
                string todaySub = "Нет данных за сегодня";
                if (stToday != null && JBool(stToday, "has_data", false))
                {
                    double up = JDbl(stToday, "grid_uptime_pct", 100);
                    int outs = JInt(stToday, "outage_count", 0);
                    int minS = JInt(stToday, "min_soc", 0);
                    todaySub = string.Format(CultureInfo.InvariantCulture, "Сегодня: 220В {0:0.0}% · откл. {1} · мин. АКБ {2}%", up, outs, minS);
                }
                var cPv = MakeMetricCard(
                    "Солнце (PV)",
                    "Солнечный вход (MPPT)",
                    pvW > 0 ? "АКТИВЕН" : "НЕТ",
                    pvW > 0 ? t.SemGreen : t.FgMuted,
                    pvW + " Вт", t.FgMain,
                    "",
                    todaySub,
                    -1, null);
                Grid.SetRow(cPv, 2); Grid.SetColumn(cPv, 2); pwrGrid.Children.Add(cPv);

                stack.Children.Add(pwrGrid);
            }

            // 4. Wireless Network (4 cards in a row)
            stack.Children.Add(MakeSectionLabel("БЕСПРОВОДНАЯ СЕТЬ (WI-FI)"));
            var wifiGrid = new Grid();
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) wifiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                wifiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            string wifiMode = JStr(d, "wifi_mode", "—");
            string wifiGen = wifiMode.StartsWith("HE") ? "Wi-Fi 6" : (wifiMode.StartsWith("VHT") ? "Wi-Fi 5" : (wifiMode == "OFF" ? "Выкл" : ""));
            string wifiCol = wifiMode.StartsWith("HE") ? t.SemGreen : (wifiMode == "OFF" ? t.SemRed : t.SemAmber);
            var w1 = MakeMiniWifiCard("Режим 5 ГГц", wifiMode, wifiGen, wifiCol, null);
            Grid.SetColumn(w1, 0); wifiGrid.Children.Add(w1);

            string rw = JStr(d, "router_wifi", "offline");
            int c24 = JInt(d, "router_clients_24", 0);
            int c5 = JInt(d, "router_clients_5", 0);
            var w2 = MakeMiniWifiCard(_routerWifiName, rw == "online" ? "ВКЛ" : "ВЫКЛ", rw == "online" ? (c24 + "/" + c5 + " кл. ↗") : "", rw == "online" ? t.SemGreen : t.SemRed, () => { _clientsNodeFilter = "router"; SwitchTab("clients"); });
            Grid.SetColumn(w2, 2); wifiGrid.Children.Add(w2);

            string m1 = JStr(d, "mesh1", "unknown");
            int m1c = JInt(d, "mesh1_clients", 0);
            var w3 = MakeMiniWifiCard(_mesh1Name, m1 == "online" ? "ВКЛ" : (m1 == "offline" ? "ВЫКЛ" : "Н/Д"), m1 == "online" ? (m1c + " кл. ↗") : "", m1 == "online" ? t.SemGreen : (m1 == "offline" ? t.SemRed : t.SemAmber), () => { _clientsNodeFilter = "mesh1"; SwitchTab("clients"); });
            Grid.SetColumn(w3, 4); wifiGrid.Children.Add(w3);

            string m2 = JStr(d, "mesh2", "unknown");
            int m2c = JInt(d, "mesh2_clients", 0);
            var w4 = MakeMiniWifiCard(_mesh2Name, m2 == "online" ? "ВКЛ" : (m2 == "offline" ? "ВЫКЛ" : "Н/Д"), m2 == "online" ? (m2c + " кл. ↗") : "", m2 == "online" ? t.SemGreen : (m2 == "offline" ? t.SemRed : t.SemAmber), () => { _clientsNodeFilter = "mesh2"; SwitchTab("clients"); });
            Grid.SetColumn(w4, 6); wifiGrid.Children.Add(w4);

            stack.Children.Add(wifiGrid);
            return stack;
        }

        private UIElement BuildProviderMiniRow(string name, string role, bool isActive, bool isPrimary, string state, string ip)
        {
            var t = _theme;
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = name + " · " + role, FontSize = 12, FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal, Foreground = B(t.FgMain) });
            left.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(ip) ? "IP: —" : ("IP: " + ip), FontSize = 10.5, Foreground = B(t.FgMuted), FontFamily = new FontFamily("Consolas, Segoe UI") });

            string label = "ОТКЛЮЧЕН";
            string col = t.SemRed;
            if (isActive) { label = "АКТИВЕН"; col = isPrimary ? t.SemGreen : t.SemAmber; }
            else if (state == "online") { label = "ОЖИДАНИЕ"; col = t.SemGreen; }
            else if (state == "connecting") { label = "ПОДКЛ."; col = t.SemAmber; }
            else if (state == "unknown") { label = "Н/Д"; col = t.FgMuted; }

            var pill = MakeStatusPill(label, col);
            Grid.SetColumn(left, 0); Grid.SetColumn(pill, 1);
            g.Children.Add(left); g.Children.Add(pill);
            return g;
        }

        private void AddConnMiniItem(Grid grid, int col, string name, Dictionary<string, object> target)
        {
            var t = _theme;
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = name, FontSize = 10.5, Foreground = B(t.FgMuted), HorizontalAlignment = HorizontalAlignment.Center });
            string val = _connLoading ? "..." : "—";
            string color = t.FgMuted;
            if (!_connLoading && target != null)
            {
                bool ok = JBool(target, "ok", false);
                int rtt = JInt(target, "rtt", 0);
                string code = JStr(target, "code", "");
                if (ok) { val = "OK · " + rtt + " ms"; color = t.SemGreen; }
                else { val = "FAIL (" + code + ")"; color = t.SemRed; }
            }
            sp.Children.Add(new TextBlock { Text = val, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B(color), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(sp, col);
            grid.Children.Add(sp);
        }

        private Border MakeMetricCard(string title, string subtitle, string badgeText, string badgeColor, string bigVal, string bigValColor, string rightMeta, string bottomMeta, double progress01, string progressColor)
        {
            var t = _theme;
            var sp = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tl = new StackPanel();
            tl.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain) });
            tl.Children.Add(new TextBlock { Text = subtitle, FontSize = 10.5, Foreground = B(t.FgMuted), Margin = new Thickness(0, 1, 0, 0) });
            var pill = MakeStatusPill(badgeText, badgeColor);
            Grid.SetColumn(tl, 0); Grid.SetColumn(pill, 1);
            top.Children.Add(tl); top.Children.Add(pill);
            sp.Children.Add(top);

            var mid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mid.Children.Add(new TextBlock { Text = bigVal, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = B(bigValColor) });
            if (!string.IsNullOrEmpty(rightMeta))
            {
                var rm = new TextBlock { Text = rightMeta, FontSize = 11.5, Foreground = B(t.FgSecondary), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 3) };
                Grid.SetColumn(rm, 1);
                mid.Children.Add(rm);
            }
            sp.Children.Add(mid);

            if (progress01 >= 0)
            {
                var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = B(t.TrackBg), Margin = new Thickness(0, 7, 0, 0) };
                var barGrid = new Grid();
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, Math.Min(1.0, progress01)), GridUnitType.Star) });
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - Math.Max(0.0, Math.Min(1.0, progress01))), GridUnitType.Star) });
                var fill = new Border { Background = B(progressColor ?? t.AccentHex), CornerRadius = new CornerRadius(2.5) };
                Grid.SetColumn(fill, 0);
                barGrid.Children.Add(fill);
                track.Child = barGrid;
                sp.Children.Add(track);
            }

            if (!string.IsNullOrEmpty(bottomMeta))
            {
                sp.Children.Add(new TextBlock { Text = bottomMeta, FontSize = 11, Foreground = B(t.FgMuted), Margin = new Thickness(0, 7, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            }
            return MakeCard(sp, new Thickness(0));
        }

        private Border MakeMiniWifiCard(string title, string val, string sub, string valColor, Action onClick)
        {
            var t = _theme;
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 11, Foreground = B(t.FgMuted), TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = val, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = B(valColor), Margin = new Thickness(0, 4, 0, 0) });
            sp.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(sub) ? " " : sub, FontSize = 10.5, Foreground = B(t.FgSecondary), Margin = new Thickness(0, 2, 0, 0) });
            var card = MakeCard(sp, new Thickness(0));
            if (onClick != null)
            {
                card.Cursor = Cursors.Hand;
                card.MouseEnter += (s, e) => card.Background = B(t.CardHover);
                card.MouseLeave += (s, e) => card.Background = B(t.CardBg);
                card.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                card.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            }
            return card;
        }

        // ============================================================
        // TAB 2: STATISTICS (Day / Week / Month / Year / Daily Calendar)
        // ============================================================
        private UIElement BuildStatsTab()
        {
            var t = _theme;
            var stack = new StackPanel();

            var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var subTabs = new StackPanel { Orientation = Orientation.Horizontal };
            subTabs.Children.Add(MakeFilterChip("День", _statsTab == "day", () => SetStatsSubTab("day")));
            subTabs.Children.Add(MakeFilterChip("Неделя", _statsTab == "week", () => SetStatsSubTab("week")));
            subTabs.Children.Add(MakeFilterChip("Месяц", _statsTab == "month", () => SetStatsSubTab("month")));
            subTabs.Children.Add(MakeFilterChip("Год", _statsTab == "year", () => SetStatsSubTab("year")));
            subTabs.Children.Add(MakeFilterChip("По дням", _statsTab == "daily", () => SetStatsSubTab("daily")));
            Grid.SetColumn(subTabs, 0);
            toolbar.Children.Add(subTabs);

            string summaryTxt = "";
            if (_statsTab != "daily" && _statsData != null)
            {
                var cur = JDict(_statsData, _statsTab);
                if (cur != null && JBool(cur, "has_data", false))
                {
                    string lbl = JStr(cur, "label", "");
                    string pf = JStr(cur, "partial_from", "");
                    summaryTxt = lbl + (string.IsNullOrEmpty(pf) ? "" : (" · учёт с " + pf));
                }
            }
            else if (_statsTab == "daily" && _dailyData != null)
            {
                int yr = JInt(_dailyData, "year", DateTime.Now.Year);
                summaryTxt = yr + " год";
            }

            var lblSum = new TextBlock { Text = summaryTxt, FontSize = 11.5, Foreground = B(t.FgMuted), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lblSum, 1);
            toolbar.Children.Add(lblSum);
            stack.Children.Add(toolbar);

            if (_statsTab == "daily")
            {
                if (_dailyLoading && _dailyData == null)
                {
                    stack.Children.Add(MakePlaceholderCard("Загрузка календаря за год..."));
                    return stack;
                }
                if (_dailyData == null)
                {
                    stack.Children.Add(MakePlaceholderCard("Нет данных календаря."));
                    return stack;
                }
                stack.Children.Add(BuildDailyCalendarView());
                return stack;
            }

            if (_statsLoading && _statsData == null)
            {
                stack.Children.Add(MakePlaceholderCard("Загрузка статистики..."));
                return stack;
            }
            var st = _statsData != null ? JDict(_statsData, _statsTab) : null;
            if (st == null || !JBool(st, "has_data", false))
            {
                stack.Children.Add(MakePlaceholderCard("Нет накопленных данных за выбранный период."));
                return stack;
            }

            stack.Children.Add(BuildStatsPeriodCards(st));
            return stack;
        }

        private void SetStatsSubTab(string tab)
        {
            _statsTab = tab;
            if (tab == "daily")
            {
                if (_dailyData == null) FetchDailyStatsAsync(_statsDailyYear);
                else RenderActiveTab();
            }
            else
            {
                if (_statsData == null) FetchStatsAsync();
                else RenderActiveTab();
            }
        }

        private UIElement BuildStatsPeriodCards(Dictionary<string, object> st)
        {
            var t = _theme;
            var root = new StackPanel();

            double up = JDbl(st, "grid_uptime_pct", 100);
            int offSec = JInt(st, "grid_off_sec", 0);
            int outages = JInt(st, "outage_count", 0);
            int maxOut = JInt(st, "max_outage_sec", 0);
            int minSoc = JInt(st, "min_soc", -1);
            int maxW = JInt(st, "max_w", -1);
            double gvMin = JDbl(st, "gv_min", 0);
            double gvMax = JDbl(st, "gv_max", 0);
            double acKwh = JDbl(st, "ac_kwh", 0);
            double gridKwh = JDbl(st, "grid_kwh", 0);

            double p1 = JDbl(st, "isp1_pct", 0);
            double p2 = JDbl(st, "isp2_pct", 0);
            double pLte = JDbl(st, "lte_pct", 0);
            double pOff = JDbl(st, "offline_pct", 0);
            int failovers = JInt(st, "failover_count", 0);
            double wanGb = JDbl(st, "wan_gb", 0);
            double lteMb = JDbl(st, "lte_mb", 0);
            var ns = JDict(st, "net_sec");
            int s1 = ns != null ? JInt(ns, "isp1", 0) : 0;
            int s2 = ns != null ? JInt(ns, "isp2", 0) : 0;
            int sLte = ns != null ? JInt(ns, "lte", 0) : 0;
            int sOff = ns != null ? JInt(ns, "offline", 0) : 0;

            var grid2 = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left: Power 220V stats
            string upCol = GetGridUptimeColor(up, outages, t.IsLight);
            var pSp = new StackPanel();
            pSp.Children.Add(MakeCardHeaderRow("Электропитание 220В", "Аптайм сети за период", outages == 0 ? "СТАБИЛЬНО" : (outages + " ОТКЛ."), upCol));
            var pMid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            pMid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pMid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pMid.Children.Add(new TextBlock { Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", up), FontSize = 22, FontWeight = FontWeights.Bold, Foreground = B(upCol) });
            var pOffLbl = new TextBlock { Text = "без света: " + FormatDuration(offSec), FontSize = 11.5, Foreground = B(t.FgMuted), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
            Grid.SetColumn(pOffLbl, 1); pMid.Children.Add(pOffLbl);
            pSp.Children.Add(pMid);

            pSp.Children.Add(MakeSingleProgressBar(up / 100.0, upCol));
            pSp.Children.Add(MakeKvRow("Макс. отключение", maxOut > 0 ? FormatDuration(maxOut) : "—"));
            if (gvMin > 0 && gvMax > 0)
            {
                string gvStr = Math.Abs(gvMin - gvMax) < 0.1
                    ? string.Format(CultureInfo.InvariantCulture, "{0:0.0} В", gvMin)
                    : string.Format(CultureInfo.InvariantCulture, "{0:0.0} – {1:0.0} В", gvMin, gvMax);
                pSp.Children.Add(MakeKvRow("Напряжение 220В", gvStr));
            }
            pSp.Children.Add(MakeKvRow("Мин. заряд " + _stationName, minSoc >= 0 ? (minSoc + "%") : "—"));
            pSp.Children.Add(MakeKvRow("Пик нагрузки AC", maxW >= 0 ? (maxW + " Вт") : "—"));
            pSp.Children.Add(MakeKvRow("Энергия (AC / Сеть)", string.Format(CultureInfo.InvariantCulture, "{0:0.0} / {1:0.0} кВт·ч", acKwh, gridKwh)));
            var pCard = MakeCard(pSp, new Thickness(0));
            Grid.SetColumn(pCard, 0); grid2.Children.Add(pCard);

            // Right: Internet stats
            var nSp = new StackPanel();
            string netCol = (failovers == 0 && pOff == 0) ? t.SemGreen : (pOff > 0 ? t.SemRed : t.SemAmber);
            nSp.Children.Add(MakeCardHeaderRow("Интернет-каналы", _isp1Name + " · " + _isp2Name + " · " + _lteName, failovers == 0 ? "ОСНОВНОЙ" : (failovers + " ПЕРЕКЛ."), netCol));
            var nMid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            nMid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nMid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nMid.Children.Add(new TextBlock { Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", p1), FontSize = 22, FontWeight = FontWeights.Bold, Foreground = B(t.SemGreen) });
            var nLbl = new TextBlock { Text = _isp1Name, FontSize = 11.5, Foreground = B(t.FgMuted), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
            Grid.SetColumn(nLbl, 1); nMid.Children.Add(nLbl);
            nSp.Children.Add(nMid);

            nSp.Children.Add(MakeMultiBar(p1, p2, pLte, pOff));
            nSp.Children.Add(MakeKvRow(_isp1Name, string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.0}%)", FormatDuration(s1), p1)));
            if (s2 > 0) nSp.Children.Add(MakeKvRow(_isp2Name, string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.0}%)", FormatDuration(s2), p2)));
            if (sLte > 0) nSp.Children.Add(MakeKvRow(_lteName, string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.0}%)", FormatDuration(sLte), pLte)));
            if (sOff > 0) nSp.Children.Add(MakeKvRow("Офлайн", string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.0}%)", FormatDuration(sOff), pOff)));
            nSp.Children.Add(MakeKvRow("Переключений на резерв", failovers.ToString()));
            if (wanGb > 0) nSp.Children.Add(MakeKvRow("Трафик WAN", string.Format(CultureInfo.InvariantCulture, "{0:0.0} ГБ", wanGb)));
            if (lteMb > 0)
            {
                string lteStr = lteMb >= 1024 ? string.Format(CultureInfo.InvariantCulture, "{0:0.00} ГБ", lteMb / 1024.0) : (Math.Round(lteMb) + " МБ");
                nSp.Children.Add(MakeKvRow("Трафик " + _lteName, lteStr));
            }
            var nCard = MakeCard(nSp, new Thickness(0));
            Grid.SetColumn(nCard, 2); grid2.Children.Add(nCard);
            root.Children.Add(grid2);

            // History list
            var histList = new List<Dictionary<string, object>>();
            if (st.ContainsKey("history") && st["history"] is IEnumerable)
            {
                foreach (var item in (IEnumerable)st["history"])
                {
                    var hd = item as Dictionary<string, object>;
                    if (hd != null) histList.Add(hd);
                }
            }
            var histSp = new StackPanel();
            histSp.Children.Add(new TextBlock { Text = "Последние переключения (" + histList.Count + ")", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain), Margin = new Thickness(0, 0, 0, 8) });
            if (histList.Count == 0)
            {
                histSp.Children.Add(new TextBlock { Text = "Переключений света и интернета за этот период не было.", FontSize = 11.5, Foreground = B(t.FgMuted) });
            }
            else
            {
                int limit = Math.Min(25, histList.Count);
                for (int i = 0; i < limit; i++)
                {
                    var h = histList[i];
                    string ht = JStr(h, "t", "");
                    string hv = JStr(h, "v", "");
                    string time = JStr(h, "time", "");
                    string dotCol = t.FgMuted;
                    string label = "";
                    if (ht == "grid")
                    {
                        bool on = hv == "1" || hv.Equals("true", StringComparison.OrdinalIgnoreCase);
                        dotCol = on ? t.SemGreen : t.SemRed;
                        int hsoc = JInt(h, "soc", -1);
                        double hgv = JDbl(h, "gv", 0);
                        label = (on ? "Свет 220В включён" : "Отключение света")
                            + (hsoc >= 0 ? (" (" + hsoc + "%)") : "")
                            + (hgv > 50 ? string.Format(CultureInfo.InvariantCulture, " · {0:0.0} В", hgv) : "");
                    }
                    else if (ht == "net")
                    {
                        if (hv == "isp1") { dotCol = t.SemGreen; label = "Интернет: " + _isp1Name + " (основной)"; }
                        else if (hv == "isp2") { dotCol = t.SemAmber; label = "Интернет: " + _isp2Name + " (резерв)"; }
                        else if (hv == "lte") { dotCol = "#38BDF8"; label = "Интернет: " + _lteName + " (резерв)"; }
                        else { dotCol = t.SemRed; label = "Интернет: офлайн"; }
                    }
                    else if (ht == "boot")
                    {
                        dotCol = t.AccentHex;
                        label = "Перезагрузка роутера";
                    }
                    else continue;

                    var row = new Grid { Margin = new Thickness(0, 2.5, 0, 2.5) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var dot = new Ellipse { Width = 7, Height = 7, Fill = B(dotCol), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                    var lbl = new TextBlock { Text = label, FontSize = 11.5, Foreground = B(t.FgMain), VerticalAlignment = VerticalAlignment.Center };
                    var tm = new TextBlock { Text = time, FontSize = 11, Foreground = B(t.FgMuted), FontFamily = new FontFamily("Consolas, Segoe UI"), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(dot, 0); Grid.SetColumn(lbl, 1); Grid.SetColumn(tm, 2);
                    row.Children.Add(dot); row.Children.Add(lbl); row.Children.Add(tm);
                    histSp.Children.Add(row);
                }
            }
            root.Children.Add(MakeCard(histSp, new Thickness(0)));
            return root;
        }

        private UIElement BuildDailyCalendarView()
        {
            var t = _theme;
            var root = new StackPanel();
            int year = JInt(_dailyData, "year", DateTime.Now.Year);
            string todayStr = JStr(_dailyData, "today", "");

            var dayMap = new Dictionary<string, Dictionary<string, object>>();
            if (_dailyData.ContainsKey("days") && _dailyData["days"] is IEnumerable)
            {
                foreach (var item in (IEnumerable)_dailyData["days"])
                {
                    var d = item as Dictionary<string, object>;
                    if (d != null)
                    {
                        string ds = JStr(d, "date", "");
                        if (!string.IsNullOrEmpty(ds)) dayMap[ds] = d;
                    }
                }
            }

            // Year nav + filter bar
            var nav = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ySp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var btnPrevY = MakeBtn("", "◀", t.CtrlBg, t.CtrlHover, t.CtrlBorder, B(t.FgMain), () => { _selectedDailyDate = null; FetchDailyStatsAsync(year - 1); });
            btnPrevY.Height = 26; btnPrevY.Padding = new Thickness(8, 0, 8, 0);
            var lblY = new TextBlock { Text = year.ToString(), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            var btnNextY = MakeBtn("", "▶", t.CtrlBg, t.CtrlHover, t.CtrlBorder, B(t.FgMain), () => { _selectedDailyDate = null; FetchDailyStatsAsync(year + 1); });
            btnNextY.Height = 26; btnNextY.Padding = new Thickness(8, 0, 8, 0);
            ySp.Children.Add(btnPrevY); ySp.Children.Add(lblY); ySp.Children.Add(btnNextY);

            var fSp = new StackPanel { Orientation = Orientation.Horizontal };
            fSp.Children.Add(MakeFilterChip("Все дни (" + dayMap.Count + ")", !_statsDailyOnlyIssues, () => { _statsDailyOnlyIssues = false; RenderActiveTab(); }));
            fSp.Children.Add(MakeFilterChip("Только со сбоями", _statsDailyOnlyIssues, () => { _statsDailyOnlyIssues = true; RenderActiveTab(); }));
            Grid.SetColumn(ySp, 0); Grid.SetColumn(fSp, 2);
            nav.Children.Add(ySp); nav.Children.Add(fSp);
            root.Children.Add(nav);

            // Compact 6-level color legend for 220V uptime
            var legSp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 10) };
            var legItems = new[]
            {
                new Tuple<string, string>("100%", GetGridUptimeColor(100, 0, t.IsLight)),
                new Tuple<string, string>("95–99%", GetGridUptimeColor(97, 1, t.IsLight)),
                new Tuple<string, string>("85–94%", GetGridUptimeColor(90, 1, t.IsLight)),
                new Tuple<string, string>("70–84%", GetGridUptimeColor(78, 1, t.IsLight)),
                new Tuple<string, string>("50–69%", GetGridUptimeColor(60, 1, t.IsLight)),
                new Tuple<string, string>("<50%", GetGridUptimeColor(30, 1, t.IsLight))
            };
            foreach (var li in legItems)
            {
                legSp.Children.Add(new Border
                {
                    Width = 9,
                    Height = 9,
                    CornerRadius = new CornerRadius(2),
                    Background = B(li.Item2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                });
                legSp.Children.Add(new TextBlock
                {
                    Text = li.Item1,
                    FontSize = 10.5,
                    Foreground = B(t.FgMuted),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                });
            }
            root.Children.Add(legSp);

            // 4x3 Month Grid
            var calGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            for (int c = 0; c < 4; c++)
            {
                if (c > 0) calGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                calGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int r = 0; r < 3; r++)
            {
                if (r > 0) calGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
                calGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            for (int m = 1; m <= 12; m++)
            {
                var mSp = new StackPanel();
                mSp.Children.Add(new TextBlock { Text = MonShortRu[m], FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgSecondary), Margin = new Thickness(0, 0, 0, 5) });

                var daysGrid = new Grid();
                for (int dcol = 0; dcol < 7; dcol++) daysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int drow = 0; drow < 6; drow++) daysGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });

                int daysInMon = DateTime.DaysInMonth(year, m);
                int firstDow = ((int)new DateTime(year, m, 1).DayOfWeek + 6) % 7; // Monday=0
                for (int day = 1; day <= daysInMon; day++)
                {
                    int idx = firstDow + day - 1;
                    int rIdx = idx / 7;
                    int cIdx = idx % 7;
                    string dstr = string.Format(CultureInfo.InvariantCulture, "{0:0000}-{1:00}-{2:00}", year, m, day);
                    Dictionary<string, object> rec = dayMap.ContainsKey(dstr) ? dayMap[dstr] : null;
                    bool isSel = string.Equals(dstr, _selectedDailyDate, StringComparison.Ordinal);

                    string fillHex = t.TrackBg;
                    string tip = string.Format(CultureInfo.InvariantCulture, "{0:00}.{1:00}.{2}", day, m, year);
                    bool clickable = false;
                    if (rec != null)
                    {
                        double gp = JDbl(rec, "grid_pct", 100);
                        double ip1 = JDbl(rec, "isp1_pct", 100);
                        double netOff = JDbl(rec, "net_off_pct", 0);
                        int outs = JInt(rec, "outages", 0);
                        int flv = JInt(rec, "failovers", 0);
                        int offS = JInt(rec, "off_sec", 0);
                        bool hasIssue = outs > 0 || flv > 0 || gp < 99.9 || ip1 < 99.0 || netOff > 0;
                        if (!_statsDailyOnlyIssues || hasIssue)
                        {
                            fillHex = GetGridUptimeColor(gp, outs, t.IsLight);
                            clickable = true;
                        }
                        tip += string.Format(CultureInfo.InvariantCulture, " · 220В: {0:0.0}%", gp)
                            + (offS > 0 ? (" (без света " + FormatDuration(offS) + ")") : "")
                            + string.Format(CultureInfo.InvariantCulture, " · {0}: {1:0}%", _isp1Name, ip1);
                    }

                    var cell = new Border
                    {
                        Background = B(fillHex),
                        CornerRadius = new CornerRadius(2.5),
                        Margin = new Thickness(1.5),
                        BorderBrush = isSel ? B(t.FgMain) : (dstr == todayStr ? B(t.AccentHex) : Brushes.Transparent),
                        BorderThickness = new Thickness(isSel || dstr == todayStr ? 1.5 : 0),
                        ToolTip = tip,
                        Cursor = clickable ? Cursors.Hand : Cursors.Arrow
                    };
                    if (clickable)
                    {
                        string capDate = dstr;
                        cell.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                        cell.MouseLeftButtonUp += (s, e) => { e.Handled = true; SelectDailyDateAsync(capDate); };
                    }
                    Grid.SetRow(cell, rIdx); Grid.SetColumn(cell, cIdx);
                    daysGrid.Children.Add(cell);
                }
                mSp.Children.Add(daysGrid);

                var mCard = MakeCard(mSp, new Thickness(0));
                mCard.Padding = new Thickness(9, 7, 9, 7);
                Grid.SetRow(mCard, ((m - 1) / 4) * 2);
                Grid.SetColumn(mCard, ((m - 1) % 4) * 2);
                calGrid.Children.Add(mCard);
            }
            root.Children.Add(calGrid);

            // Selected day detail panel
            if (!string.IsNullOrEmpty(_selectedDailyDate))
            {
                var dHead = new Grid { Margin = new Thickness(0, 2, 0, 8) };
                dHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                dHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                dHead.Children.Add(new TextBlock { Text = "Детализация за " + _selectedDailyDate, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain), VerticalAlignment = VerticalAlignment.Center });
                var btnClsDay = MakeBtn("", "Скрыть", t.CtrlBg, t.CtrlHover, t.CtrlBorder, B(t.FgMain), () => { _selectedDailyDate = null; RenderActiveTab(); });
                btnClsDay.Height = 26;
                Grid.SetColumn(btnClsDay, 1); dHead.Children.Add(btnClsDay);
                root.Children.Add(dHead);

                if (_dailyDateLoading && !_dailyDateCache.ContainsKey(_selectedDailyDate))
                {
                    root.Children.Add(MakePlaceholderCard("Загрузка событий за " + _selectedDailyDate + "..."));
                }
                else if (_dailyDateCache.ContainsKey(_selectedDailyDate))
                {
                    var dayObj = _dailyDateCache[_selectedDailyDate];
                    if (dayObj != null && JBool(dayObj, "has_data", false))
                        root.Children.Add(BuildStatsPeriodCards(dayObj));
                    else
                        root.Children.Add(MakePlaceholderCard("Нет детальных данных за выбранный день."));
                }
            }
            else
            {
                root.Children.Add(new TextBlock
                {
                    Text = "Нажмите на любой цветной день в календаре, чтобы посмотреть подробную статистику и переключения.",
                    FontSize = 11.5,
                    Foreground = B(t.FgMuted),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            return root;
        }

        // ============================================================
        // TAB 3: WI-FI CLIENTS
        // ============================================================
        private UIElement BuildClientsTab()
        {
            var t = _theme;
            var stack = new StackPanel();

            if (_clientsLoading && _clientsList == null)
            {
                stack.Children.Add(MakePlaceholderCard("Загрузка подключённых устройств..."));
                return stack;
            }
            var all = _clientsList ?? new List<Dictionary<string, object>>();
            int cntRouter = 0, cntMesh1 = 0, cntMesh2 = 0;
            foreach (var c in all)
            {
                string nk = JStr(c, "node_key", "router");
                if (nk == "mesh1") cntMesh1++;
                else if (nk == "mesh2") cntMesh2++;
                else cntRouter++;
            }

            // Filter by node first to show accurate connection counts for active node selection
            var byNode = new List<Dictionary<string, object>>();
            int cnt24 = 0, cnt5 = 0, cntLan = 0;
            foreach (var c in all)
            {
                string nk = JStr(c, "node_key", "router");
                if (_clientsNodeFilter != "all" && nk != _clientsNodeFilter) continue;
                byNode.Add(c);
                string conn = JStr(c, "conn", "");
                string band = JStr(c, "band", "");
                if (conn == "lan" || band.Equals("LAN", StringComparison.OrdinalIgnoreCase)) cntLan++;
                else if (band.IndexOf("5", StringComparison.Ordinal) >= 0) cnt5++;
                else cnt24++;
            }

            var bar = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nodeChips = new WrapPanel { Orientation = Orientation.Horizontal };
            nodeChips.Children.Add(MakeFilterChip("Все (" + all.Count + ")", _clientsNodeFilter == "all", () => { _clientsNodeFilter = "all"; RenderActiveTab(); }));
            nodeChips.Children.Add(MakeFilterChip(_routerWifiName + " (" + cntRouter + ")", _clientsNodeFilter == "router", () => { _clientsNodeFilter = "router"; RenderActiveTab(); }));
            nodeChips.Children.Add(MakeFilterChip(_mesh1Name + " (" + cntMesh1 + ")", _clientsNodeFilter == "mesh1", () => { _clientsNodeFilter = "mesh1"; RenderActiveTab(); }));
            nodeChips.Children.Add(MakeFilterChip(_mesh2Name + " (" + cntMesh2 + ")", _clientsNodeFilter == "mesh2", () => { _clientsNodeFilter = "mesh2"; RenderActiveTab(); }));
            Grid.SetColumn(nodeChips, 0);
            bar.Children.Add(nodeChips);

            var bandChips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            bandChips.Children.Add(MakeFilterChip("Все", _clientsFilter == "all", () => { _clientsFilter = "all"; RenderActiveTab(); }));
            bandChips.Children.Add(MakeFilterChip("5G (" + cnt5 + ")", _clientsFilter == "5", () => { _clientsFilter = "5"; RenderActiveTab(); }));
            bandChips.Children.Add(MakeFilterChip("2.4G (" + cnt24 + ")", _clientsFilter == "24", () => { _clientsFilter = "24"; RenderActiveTab(); }));
            bandChips.Children.Add(MakeFilterChip("LAN (" + cntLan + ")", _clientsFilter == "lan", () => { _clientsFilter = "lan"; RenderActiveTab(); }));
            Grid.SetColumn(bandChips, 1);
            bar.Children.Add(bandChips);
            stack.Children.Add(bar);

            var filtered = new List<Dictionary<string, object>>();
            foreach (var c in byNode)
            {
                string conn = JStr(c, "conn", "");
                string band = JStr(c, "band", "");
                bool isLan = (conn == "lan" || band.Equals("LAN", StringComparison.OrdinalIgnoreCase));
                bool is5 = !isLan && band.IndexOf("5", StringComparison.Ordinal) >= 0;
                if (_clientsFilter == "lan" && !isLan) continue;
                if (_clientsFilter == "5" && !is5) continue;
                if (_clientsFilter == "24" && (isLan || is5)) continue;
                filtered.Add(c);
            }

            if (filtered.Count == 0)
            {
                stack.Children.Add(MakePlaceholderCard("Нет активных подключений по выбранному фильтру."));
                return stack;
            }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int rows = (filtered.Count + 1) / 2;
            for (int r = 0; r < rows; r++)
            {
                if (r > 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            for (int i = 0; i < filtered.Count; i++)
            {
                var c = filtered[i];
                string host = JStr(c, "host", "—");
                string ip = JStr(c, "ip", "—");
                string mac = JStr(c, "mac", "").ToUpperInvariant();
                string band = JStr(c, "band", "");
                string sig = JStr(c, "signal", "");
                string rate = JStr(c, "rate", "");
                string conn = JStr(c, "conn", "");
                string nodeKey = JStr(c, "node_key", "router");
                string nodeName = JStr(c, "node_name", "");
                if (string.IsNullOrEmpty(nodeName))
                    nodeName = (nodeKey == "mesh1") ? _mesh1Name : ((nodeKey == "mesh2") ? _mesh2Name : _routerWifiName);
                bool isLan = (conn == "lan" || band.Equals("LAN", StringComparison.OrdinalIgnoreCase));
                bool is5 = !isLan && band.IndexOf("5", StringComparison.Ordinal) >= 0;

                string sigLabel;
                string sigCol;
                if (isLan)
                {
                    sigLabel = "Кабель";
                    sigCol = t.SemGreen;
                }
                else
                {
                    int sigNum = -100;
                    var m = Regex.Match(sig, @"-?\d+");
                    if (m.Success) int.TryParse(m.Value, out sigNum);
                    sigLabel = sig;
                    sigCol = sigNum < -75 ? t.SemRed : (sigNum < -65 ? t.SemAmber : t.SemGreen);
                }

                var cs = new StackPanel();
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.Children.Add(new TextBlock { Text = host, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = B(t.FgMain), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = host });
                var sigTb = new TextBlock { Text = sigLabel, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B(sigCol), Margin = new Thickness(8, 0, 0, 0) };
                Grid.SetColumn(sigTb, 1); top.Children.Add(sigTb);
                cs.Children.Add(top);

                var mid = new Grid { Margin = new Thickness(0, 5, 0, 0) };
                mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                mid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                mid.Children.Add(new TextBlock { Text = ip + " · " + nodeName, FontSize = 11, Foreground = B(t.FgSecondary), TextTrimming = TextTrimming.CharacterEllipsis });
                var bandPill = MakeStatusPill(isLan ? "LAN" : (is5 ? "5 GHz" : "2.4 GHz"), isLan ? t.SemGreen : (is5 ? t.AccentHex : t.FgMuted));
                Grid.SetColumn(bandPill, 1); mid.Children.Add(bandPill);
                cs.Children.Add(mid);

                var bot = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                bot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bot.Children.Add(new TextBlock { Text = mac, FontSize = 10.5, Foreground = B(t.FgMuted), FontFamily = new FontFamily("Consolas, Segoe UI") });
                var rateTb = new TextBlock { Text = rate, FontSize = 10.5, Foreground = B(t.FgMuted), FontFamily = new FontFamily("Consolas, Segoe UI") };
                Grid.SetColumn(rateTb, 1); bot.Children.Add(rateTb);
                cs.Children.Add(bot);

                var card = MakeCard(cs, new Thickness(0));
                card.Padding = new Thickness(12, 10, 12, 10);
                Grid.SetRow(card, (i / 2) * 2);
                Grid.SetColumn(card, (i % 2) * 2);
                grid.Children.Add(card);
            }
            stack.Children.Add(grid);
            return stack;
        }

        // ============================================================
        // TAB 4: LOGS (mwan3)
        // ============================================================
        private UIElement BuildLogsTab()
        {
            var t = _theme;
            var stack = new StackPanel();

            var raw = _logsCleared ? new List<string>() : (_logsList ?? new List<string>());
            var filtered = new List<string>();
            foreach (var line in raw)
            {
                if (_logFilter == "errors")
                {
                    if (!Regex.IsMatch(line, "warn|err|error|fail|ОТКЛЮЧЕНИЕ СВЕТА|НИЗКИЙ ЗАРЯД|потеряна связь", RegexOptions.IgnoreCase))
                        continue;
                }
                else if (_logFilter == "scenarios")
                {
                    if (!Regex.IsMatch(line, "СЦЕНАРИЙ|scenario|wan.*is|offline|online|ОТКЛЮЧЕНИЕ СВЕТА|СВЕТ ВКЛЮЧ", RegexOptions.IgnoreCase))
                        continue;
                }
                filtered.Add(line);
            }

            var bar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var filters = new StackPanel { Orientation = Orientation.Horizontal };
            filters.Children.Add(MakeFilterChip("Все (" + raw.Count + ")", _logFilter == "all", () => { _logFilter = "all"; RenderActiveTab(); }));
            filters.Children.Add(MakeFilterChip("Ошибки", _logFilter == "errors", () => { _logFilter = "errors"; RenderActiveTab(); }));
            filters.Children.Add(MakeFilterChip("Сценарии", _logFilter == "scenarios", () => { _logFilter = "scenarios"; RenderActiveTab(); }));
            Grid.SetColumn(filters, 0); bar.Children.Add(filters);

            var acts = new StackPanel { Orientation = Orientation.Horizontal };
            var btnAuto = MakeFilterChip(_logsAutoRefresh ? "Авто: ВКЛ" : "Авто: ВЫКЛ", _logsAutoRefresh, () => { _logsAutoRefresh = !_logsAutoRefresh; RenderActiveTab(); });
            var btnClear = MakeBtn("", "Очистить", t.CtrlBg, t.CtrlHover, t.CtrlBorder, B(t.FgMain), () => { _logsCleared = true; RenderActiveTab(); });
            btnClear.Height = 27; btnClear.Margin = new Thickness(4, 0, 4, 0);
            var btnDown = MakeBtn("", "Вниз", t.CtrlBg, t.CtrlHover, t.CtrlBorder, B(t.FgMain), () => { if (_mainScroll != null) _mainScroll.ScrollToEnd(); });
            btnDown.Height = 27;
            acts.Children.Add(btnAuto); acts.Children.Add(btnClear); acts.Children.Add(btnDown);
            Grid.SetColumn(acts, 2); bar.Children.Add(acts);
            stack.Children.Add(bar);

            if (_logsLoading && _logsList == null)
            {
                stack.Children.Add(MakePlaceholderCard("Загрузка журнала..."));
                return stack;
            }
            if (filtered.Count == 0)
            {
                stack.Children.Add(MakePlaceholderCard(_logsCleared ? "Окно журнала очищено. Нажмите «Обновить» в шапке." : "Нет записей по выбранному фильтру."));
                return stack;
            }

            // Render last 120 matching entries for snappy WPF scrolling
            int start = Math.Max(0, filtered.Count - 120);
            var listSp = new StackPanel();
            for (int i = start; i < filtered.Count; i++)
            {
                string line = filtered[i];
                string timeStr = "";
                string level = "INFO";
                string lvlCol = t.FgMuted;
                string msg = line;

                var tm = Regex.Match(line, @"\b(\d{2}:\d{2}:\d{2})\b");
                if (tm.Success) timeStr = tm.Groups[1].Value;
                if (Regex.IsMatch(line, @"\berr|error|fail\b", RegexOptions.IgnoreCase)) { level = "ERR"; lvlCol = t.SemRed; }
                else if (Regex.IsMatch(line, @"\bwarn", RegexOptions.IgnoreCase)) { level = "WARN"; lvlCol = t.SemAmber; }
                else if (Regex.IsMatch(line, @"\bnotice\b", RegexOptions.IgnoreCase)) { level = "NOTE"; lvlCol = t.AccentHex; }

                int colon = line.IndexOf(": ", StringComparison.Ordinal);
                if (colon > 12 && colon < line.Length - 2) msg = line.Substring(colon + 2);

                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var tTb = new TextBlock { Text = timeStr, FontSize = 10.5, Foreground = B(t.FgMuted), FontFamily = new FontFamily("Consolas, Segoe UI"), VerticalAlignment = VerticalAlignment.Top };
                var lTb = new TextBlock { Text = level, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B(lvlCol), VerticalAlignment = VerticalAlignment.Top };
                var mTb = new TextBlock { Text = msg, FontSize = 11.2, Foreground = B(t.FgMain), TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas, Segoe UI") };
                Grid.SetColumn(tTb, 0); Grid.SetColumn(lTb, 1); Grid.SetColumn(mTb, 2);
                row.Children.Add(tTb); row.Children.Add(lTb); row.Children.Add(mTb);
                listSp.Children.Add(row);

                if (i < filtered.Count - 1)
                    listSp.Children.Add(new Border { Height = 1, Background = B(t.SeparatorBg), Margin = new Thickness(0, 2, 0, 2) });
            }
            stack.Children.Add(MakeCard(listSp, new Thickness(0)));
            return stack;
        }

        internal static Style CreateFluentScrollBarStyle(bool isLight)
        {
            string thumbNormal = isLight ? "#36000000" : "#3EFFFFFF";
            string thumbHover = isLight ? "#62000000" : "#6EFFFFFF";
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'" +
                " xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'" +
                " TargetType='{x:Type ScrollBar}'>" +
                "  <Setter Property='Width' Value='10'/>" +
                "  <Setter Property='MinWidth' Value='10'/>" +
                "  <Setter Property='Background' Value='Transparent'/>" +
                "  <Setter Property='Margin' Value='0,4,3,4'/>" +
                "  <Setter Property='Template'>" +
                "    <Setter.Value>" +
                "      <ControlTemplate TargetType='{x:Type ScrollBar}'>" +
                "        <Grid Background='Transparent'>" +
                "          <Track x:Name='PART_Track' IsDirectionReversed='True'>" +
                "            <Track.DecreaseRepeatButton>" +
                "              <RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/>" +
                "            </Track.DecreaseRepeatButton>" +
                "            <Track.IncreaseRepeatButton>" +
                "              <RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/>" +
                "            </Track.IncreaseRepeatButton>" +
                "            <Track.Thumb>" +
                "              <Thumb>" +
                "                <Thumb.Template>" +
                "                  <ControlTemplate TargetType='{x:Type Thumb}'>" +
                "                    <Border x:Name='ThumbPill' Width='4' HorizontalAlignment='Right' Margin='0,0,1,0' CornerRadius='2' Background='" + thumbNormal + "'/>" +
                "                    <ControlTemplate.Triggers>" +
                "                      <Trigger Property='IsMouseOver' Value='True'>" +
                "                        <Setter TargetName='ThumbPill' Property='Width' Value='6'/>" +
                "                        <Setter TargetName='ThumbPill' Property='CornerRadius' Value='3'/>" +
                "                        <Setter TargetName='ThumbPill' Property='Background' Value='" + thumbHover + "'/>" +
                "                      </Trigger>" +
                "                      <Trigger Property='IsDragging' Value='True'>" +
                "                        <Setter TargetName='ThumbPill' Property='Width' Value='6'/>" +
                "                        <Setter TargetName='ThumbPill' Property='CornerRadius' Value='3'/>" +
                "                        <Setter TargetName='ThumbPill' Property='Background' Value='" + thumbHover + "'/>" +
                "                      </Trigger>" +
                "                    </ControlTemplate.Triggers>" +
                "                  </ControlTemplate>" +
                "                </Thumb.Template>" +
                "              </Thumb>" +
                "            </Track.Thumb>" +
                "          </Track>" +
                "        </Grid>" +
                "      </ControlTemplate>" +
                "    </Setter.Value>" +
                "  </Setter>" +
                "</Style>";
            return (Style)XamlReader.Parse(xaml);
        }

        // ============================================================
        // SHARED UI BUILDERS
        // ============================================================
        private TextBlock MakeSectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B(_theme.FgMuted),
                Margin = new Thickness(2, 2, 0, 7)
            };
        }

        private Border MakeCard(UIElement child, Thickness margin)
        {
            return new Border
            {
                Background = B(_theme.CardBg),
                BorderBrush = B(_theme.CardBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = margin,
                Child = child
            };
        }

        private Border MakePlaceholderCard(string msg)
        {
            return MakeCard(new TextBlock
            {
                Text = msg,
                FontSize = 12,
                Foreground = B(_theme.FgMuted),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 16, 0, 16)
            }, new Thickness(0));
        }

        private UIElement MakeCardHeaderRow(string title, string sub, string badgeText, string badgeColor)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = B(_theme.FgMain) });
            sp.Children.Add(new TextBlock { Text = sub, FontSize = 10.5, Foreground = B(_theme.FgMuted), Margin = new Thickness(0, 1, 0, 0) });
            var pill = MakeStatusPill(badgeText, badgeColor);
            Grid.SetColumn(sp, 0); Grid.SetColumn(pill, 1);
            g.Children.Add(sp); g.Children.Add(pill);
            return g;
        }

        private Border MakeStatusPill(string text, string colorHex)
        {
            var b = new Border
            {
                Background = B(_theme.BadgeBg),
                BorderBrush = B(_theme.CardBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = B(colorHex), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B(colorHex), VerticalAlignment = VerticalAlignment.Center });
            b.Child = sp;
            return b;
        }

        private UIElement MakeSingleProgressBar(double ratio01, string colorHex)
        {
            double r = Math.Max(0.0, Math.Min(1.0, ratio01));
            var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = B(_theme.TrackBg), Margin = new Thickness(0, 7, 0, 8) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, r), GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - r), GridUnitType.Star) });
            var fill = new Border { Background = B(colorHex), CornerRadius = new CornerRadius(2.5) };
            Grid.SetColumn(fill, 0); g.Children.Add(fill);
            track.Child = g;
            return track;
        }

        private UIElement MakeMultiBar(double p1, double p2, double pLte, double pOff)
        {
            var t = _theme;
            double total = p1 + p2 + pLte + pOff;
            if (total <= 0.01) return MakeSingleProgressBar(0, t.TrackBg);
            var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = B(t.TrackBg), Margin = new Thickness(0, 7, 0, 8), ClipToBounds = true };
            var g = new Grid();
            int c = 0;
            Action<double, string> addSeg = (val, hex) =>
            {
                if (val <= 0.05) return;
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(val, GridUnitType.Star) });
                var seg = new Border { Background = B(hex) };
                Grid.SetColumn(seg, c++);
                g.Children.Add(seg);
            };
            addSeg(p1, t.SemGreen);
            addSeg(p2, t.SemAmber);
            addSeg(pLte, "#38BDF8");
            addSeg(pOff, t.SemRed);
            track.Child = g;
            return track;
        }

        private UIElement MakeKvRow(string key, string val)
        {
            var g = new Grid { Margin = new Thickness(0, 2.5, 0, 2.5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = key, FontSize = 11.5, Foreground = B(_theme.FgMuted) });
            var v = new TextBlock { Text = val, FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = B(_theme.FgMain) };
            Grid.SetColumn(v, 1); g.Children.Add(v);
            return g;
        }

        private Border MakeFilterChip(string text, bool active, Action onClick)
        {
            var t = _theme;
            var bg = active ? B(t.AccentSoftBgHex) : B(t.CtrlBg);
            var hv = active ? B(t.AccentSoftBgHex) : B(t.CtrlHover);
            var bd = active ? B(t.AccentHex) : B(t.CtrlBorder);
            var b = new Border
            {
                Background = bg,
                BorderBrush = bd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 5, 0),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal, Foreground = active ? B(t.FgMain) : B(t.FgSecondary) }
            };
            b.MouseEnter += (s, e) => b.Background = hv;
            b.MouseLeave += (s, e) => b.Background = bg;
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private Border MakeBtn(string glyph, string text, string bgHex, string hoverHex, string borderHex, Brush fg, Action onClick)
        {
            var normal = B(bgHex);
            var hover = B(hoverHex);
            var b = new Border
            {
                Background = normal,
                BorderBrush = B(borderHex),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 0, 10, 0),
                Cursor = Cursors.Hand
            };
            b.MouseEnter += (s, e) => b.Background = hover;
            b.MouseLeave += (s, e) => b.Background = normal;
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrEmpty(glyph))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 11.5,
                    Foreground = fg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, string.IsNullOrEmpty(text) ? 0 : 6, 0)
                });
            }
            if (!string.IsNullOrEmpty(text))
                sp.Children.Add(new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
            b.Child = sp;
            return b;
        }

        internal static string GetGridUptimeColor(double pct, int outages, bool isLight)
        {
            if (pct >= 99.95 && outages <= 0) return isLight ? "#15803D" : "#34D399";
            if (pct >= 95.0) return isLight ? "#65A30D" : "#A3E635";
            if (pct >= 85.0) return isLight ? "#CA8A04" : "#FACC15";
            if (pct >= 70.0) return isLight ? "#EA580C" : "#FB923C";
            if (pct >= 50.0) return isLight ? "#DC2626" : "#F87171";
            return isLight ? "#B91C1C" : "#EF4444";
        }

        // ============================================================
        // FORMAT & JSON HELPERS
        // ============================================================
        private static string FormatEstMin(int mins)
        {
            if (mins <= 0) return "";
            int h = mins / 60;
            int m = mins % 60;
            if (h > 0) return string.Format("{0}ч {1:00}м", h, m);
            return m + "м";
        }

        private static string FormatDuration(int sec)
        {
            if (sec < 60) return sec + "с";
            int totalMin = (int)Math.Round(sec / 60.0);
            int d = totalMin / 1440;
            int rem = totalMin % 1440;
            int h = rem / 60;
            int m = rem % 60;
            if (d > 0) return h > 0 ? string.Format("{0}д {1}ч {2:00}м", d, h, m) : string.Format("{0}д {1}м", d, m);
            if (h > 0) return string.Format("{0}ч {1:00}м", h, m);
            return m + "м";
        }

        private static Dictionary<string, object> JDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        private static string JStr(Dictionary<string, object> d, string key, string defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            return Convert.ToString(d[key], CultureInfo.InvariantCulture) ?? defVal;
        }

        private static bool JBool(Dictionary<string, object> d, string key, bool defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try { return Convert.ToBoolean(d[key], CultureInfo.InvariantCulture); } catch { return defVal; }
        }

        private static double JDbl(Dictionary<string, object> d, string key, double defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try { return Convert.ToDouble(d[key], CultureInfo.InvariantCulture); } catch { return defVal; }
        }

        private static int JInt(Dictionary<string, object> d, string key, int defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try { return Convert.ToInt32(Math.Round(Convert.ToDouble(d[key], CultureInfo.InvariantCulture))); } catch { return defVal; }
        }
    }
}
