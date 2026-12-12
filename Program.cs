using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Forms = System.Windows.Forms;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace LensaTerjemah
{
    public class LangOption
    {
        public string Code;
        public string Display;
        public string OcrPrefix;
        public string DeepLCode;

        public override string ToString()
        {
            return Code;
        }
    }

    public class OverlayWindow : Window
    {
        private const double ToolbarHeight = 32.0;

        private static readonly LangOption[] SourceLangs = new[]
        {
            new LangOption { Code = "Auto", Display = "Otomatis (Profil Windows)", OcrPrefix = null, DeepLCode = null },
            new LangOption { Code = "EN", Display = "Inggris", OcrPrefix = "en", DeepLCode = "EN" },
            new LangOption { Code = "JA", Display = "Jepang", OcrPrefix = "ja", DeepLCode = "JA" },
            new LangOption { Code = "ZH", Display = "Mandarin", OcrPrefix = "zh-Hans", DeepLCode = "ZH" },
            new LangOption { Code = "KO", Display = "Korea", OcrPrefix = "ko", DeepLCode = "KO" },
            new LangOption { Code = "ID", Display = "Indonesia", OcrPrefix = "id", DeepLCode = "ID" },
        };

        private static readonly LangOption[] TargetLangs = new[]
        {
            new LangOption { Code = "ID", Display = "Indonesia", DeepLCode = "ID" },
            new LangOption { Code = "EN", Display = "Inggris", DeepLCode = "EN-US" },
            new LangOption { Code = "JA", Display = "Jepang", DeepLCode = "JA" },
            new LangOption { Code = "ZH", Display = "Mandarin", DeepLCode = "ZH-HANS" },
            new LangOption { Code = "KO", Display = "Korea", DeepLCode = "KO" },
        };

        private IntPtr _hwnd = IntPtr.Zero;
        private HwndSource _hwndSource;
        private IntPtr _keyboardHook = IntPtr.Zero;
        private Win32Helper.LowLevelKeyboardProc _keyboardProc;
        private long _lastTTapTick = 0;
        private bool _tKeyDown = false;
        private long _lastSTapTick = 0;
        private bool _sKeyDown = false;
        private long _lastOtherKeyTick = 0;

        // State Snip-to-Translate (pilih area cepat seperti Win+Shift+S)
        private bool _isSnipping = false;
        private bool _isDraggingSnip = false;
        private WpfPoint _snipStart;
        private PhysicalRect _snipMonitorRect;
        private double _lastRenderOffsetX = 0;
        private double _lastRenderOffsetY = 0;
        private Canvas _snipCanvas;
        private Border _snipSelectionBox;
        private Border _snipHintBanner;

        private Forms.NotifyIcon _trayIcon;
        private Icon _trayIconBitmap;

        private AppConfig _config;
        private string _configPath;
        private bool _clickThrough = false;
        private bool _isProcessing = false;
        private bool _inPlaceMode = true;
        private bool _fullscreenMode = true;
        private bool _isStandby = false;
        private double _savedBoxLeft = 180;
        private double _savedBoxTop = 140;
        private double _savedBoxWidth = 540;
        private double _savedBoxHeight = 260;

        private string _lastTranslated = "";
        private List<OcrBlock> _lastBlocks = new List<OcrBlock>();
        private List<string> _lastTranslatedBlocks = new List<string>();
        private double _lastCaptureDpi = 1.0;

        // Elemen UI utama
        private RowDefinition _toolbarRowDef;
        private Border _toolbarBorder;
        private TextBlock _titleLabel;
        private StackPanel _toolbarControls;
        private ComboBox _srcCombo;
        private ComboBox _dstCombo;
        private Button _btnTranslate;
        private Button _btnViewMode;
        private Button _btnModeSwitch;
        private Button _btnClear;
        private Button _btnLock;

        private Border _frameBorder;
        private Canvas _inPlaceCanvas;
        private Border _statusBadge;
        private TextBlock _statusBadgeText;

        private Border _resultPanel;
        private TextBlock _resultHeader;
        private Button _btnCopy;
        private TextBox _resultText;
        private TextBlock _originalHeader;
        private TextBlock _originalText;

        private Border _loadingPanel;
        private Border _errorPanel;
        private TextBlock _errorTitle;
        private TextBlock _errorDetail;
        private Button _btnOpenSettingsFromError;

        private Border _settingsPanel;
        private ComboBox _providerCombo;
        private TextBlock _apiKeyLabel;
        private PasswordBox _apiKeyBox;
        private StackPanel _modelRow;
        private TextBox _geminiModelBox;
        private CheckBox _chkShowOriginal;
        private CheckBox _chkFullscreenStandby;
        private CheckBox _chkDoubleTapT;
        private CheckBox _chkAutoFallback429;
        private CheckBox _chkAutoStart;
        private Slider _opacitySlider;
        private TextBlock _opacityValueLabel;
        private Slider _fontScaleSlider;
        private TextBlock _fontScaleValueLabel;
        private TextBlock _settingsFeedback;
        private TextBlock _ocrLangsInfo;
        private TextBlock _configPathInfo;

        private readonly List<Thumb> _resizeThumbs = new List<Thumb>();

        public OverlayWindow()
        {
            string cfgWarn;
            _config = ConfigManager.LoadOrCreate(out _configPath, out cfgWarn);
            _fullscreenMode = _config.start_fullscreen_standby;

            Title = "LensaTerjemah";
            Width = _savedBoxWidth;
            Height = _savedBoxHeight;
            MinWidth = 340;
            MinHeight = 140;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = WpfBrushes.Transparent;
            Topmost = true;
            ShowInTaskbar = !_fullscreenMode;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            BuildUi();
            ApplyConfigToUi();
            ApplyModeVisuals();

            if (!string.IsNullOrEmpty(cfgWarn))
            {
                _statusBadgeText.Text = "⚠ " + cfgWarn;
            }

            SourceInitialized += OnSourceInitialized;
            Loaded += OnWindowLoaded;
            Closing += OnWindowClosing;
            KeyDown += OnWindowKeyDown;
            SizeChanged += (s, e) => UpdateIdleStatusBadge();
            LocationChanged += (s, e) => UpdateIdleStatusBadge();
        }

        private void BuildUi()
        {
            Grid root = new Grid();
            _toolbarRowDef = new RowDefinition { Height = new GridLength(ToolbarHeight) };
            root.RowDefinitions.Add(_toolbarRowDef);
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // === BINGKAI AREA TANGKAP ===
            Grid frameGrid = new Grid();
            Grid.SetRow(frameGrid, 1);

            _frameBorder = new Border
            {
                Background = WpfBrushes.Transparent,
                BorderBrush = new SolidColorBrush(WpfColor.FromArgb(225, 56, 189, 248)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(0, 0, 6, 6)
            };

            Grid innerOverlay = new Grid();

            // 0. Canvas In-Place Overlay (gaya Google Lens: teks ditempel tepat di posisi teks asli)
            _inPlaceCanvas = new Canvas
            {
                Background = WpfBrushes.Transparent,
                ClipToBounds = true,
                Visibility = Visibility.Collapsed
            };
            innerOverlay.Children.Add(_inPlaceCanvas);

            // 1. Lencana status tipis saat Idle / info ringkas hasil
            _statusBadgeText = new TextBlock
            {
                Text = "Tekan T 2× (layar penuh) | Ctrl+Shift+T: Terjemah",
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225))
            };
            _statusBadge = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(190, 15, 23, 42)),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false,
                Child = _statusBadgeText
            };
            innerOverlay.Children.Add(_statusBadge);

            // 2. Panel Loading
            _loadingPanel = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(200, 12, 16, 24)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(18, 10, 18, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text = "Menangkap layar, membaca OCR & menerjemahkan...",
                    Foreground = new SolidColorBrush(WpfColor.FromRgb(186, 230, 253)),
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            innerOverlay.Children.Add(_loadingPanel);

            // 3. Panel Hasil Terjemahan (mode Daftar)
            _resultPanel = BuildResultPanel();
            innerOverlay.Children.Add(_resultPanel);

            // 4. Panel Error
            _errorPanel = BuildErrorPanel();
            innerOverlay.Children.Add(_errorPanel);

            // 5. Panel Pengaturan
            _settingsPanel = BuildSettingsPanel();
            innerOverlay.Children.Add(_settingsPanel);

            // 6. Canvas Snip-to-Translate (pilih area cepat seperti Win+Shift+S)
            _snipCanvas = BuildSnipCanvas();
            innerOverlay.Children.Add(_snipCanvas);

            _frameBorder.Child = innerOverlay;
            frameGrid.Children.Add(_frameBorder);
            root.Children.Add(frameGrid);

            // === TOOLBAR ATAS (di atas frameGrid agar di mode Layar Penuh mengambang rapi di tengah atas) ===
            _toolbarBorder = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(235, 15, 23, 42)),
                CornerRadius = new CornerRadius(6, 6, 0, 0),
                Padding = new Thickness(8, 0, 6, 0),
                Height = ToolbarHeight
            };
            _toolbarBorder.MouseLeftButtonDown += (s, e) =>
            {
                if (!_clickThrough && !_fullscreenMode && e.LeftButton == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };

            DockPanel dock = new DockPanel { LastChildFill = true };

            _toolbarControls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(_toolbarControls, Dock.Right);

            _srcCombo = MakeCombo(SourceLangs, 54);
            _srcCombo.SelectionChanged += (s, e) => SaveLangPrefs();

            TextBlock arrow = new TextBlock
            {
                Text = "→",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0),
                FontSize = 12
            };

            _dstCombo = MakeCombo(TargetLangs, 48);
            _dstCombo.SelectionChanged += (s, e) => SaveLangPrefs();

            _btnTranslate = MakeToolbarButton("Terjemah", WpfColor.FromRgb(125, 211, 252), "Tangkap, OCR & Terjemahkan (T 2× / Ctrl+Shift+T)");
            _btnTranslate.Click += (s, e) => TriggerTranslate();

            Button btnSnip = MakeToolbarButton("Area", WpfColor.FromRgb(167, 243, 208), "Pilih area layar cepat seperti Win+Shift+S (Ctrl+Shift+S)");
            btnSnip.Click += (s, e) => StartSnipMode();

            _btnViewMode = MakeToolbarButton("Daftar", WpfColor.FromRgb(203, 213, 225), "Ganti tampilan antara Posisi (gaya Google Lens) dan Daftar");
            _btnViewMode.Visibility = Visibility.Collapsed;
            _btnViewMode.Click += (s, e) => ToggleViewMode();

            _btnModeSwitch = MakeToolbarButton("Kotak", WpfColor.FromRgb(203, 213, 225), "Beralih antara Mode Layar Penuh (T 2×) dan Mode Kotak geser");
            _btnModeSwitch.Click += (s, e) => SwitchOverlayMode(!_fullscreenMode);

            _btnClear = MakeToolbarButton("Bersih", WpfColor.FromRgb(226, 232, 240), "Bersihkan / sembunyikan overlay (S 2× / Esc)");
            _btnClear.Visibility = Visibility.Collapsed;
            _btnClear.Click += (s, e) => DismissOrIdle();

            Button btnSettings = MakeToolbarButton("⚙", WpfColor.FromRgb(226, 232, 240), "Pengaturan Mesin Terjemahan, tampilan & pintasan");
            btnSettings.Click += (s, e) =>
            {
                if (_settingsPanel.Visibility == Visibility.Visible) DismissOrIdle();
                else OpenSettings();
            };

            _btnLock = MakeToolbarButton("🔒", WpfColor.FromRgb(251, 191, 36), "Mode Kunci / Klik Tembus (Ctrl+Shift+L untuk buka)");
            _btnLock.Click += (s, e) => SetLockMode(true);

            Button btnClose = MakeToolbarButton("✕", WpfColor.FromRgb(248, 113, 113), "Sembunyikan ke Tray (di mode Layar Penuh) atau Keluar");
            btnClose.Click += (s, e) =>
            {
                if (_fullscreenMode) EnterStandby();
                else Close();
            };

            _toolbarControls.Children.Add(_srcCombo);
            _toolbarControls.Children.Add(arrow);
            _toolbarControls.Children.Add(_dstCombo);
            _toolbarControls.Children.Add(_btnTranslate);
            _toolbarControls.Children.Add(btnSnip);
            _toolbarControls.Children.Add(_btnViewMode);
            _toolbarControls.Children.Add(_btnModeSwitch);
            _toolbarControls.Children.Add(_btnClear);
            _toolbarControls.Children.Add(btnSettings);
            _toolbarControls.Children.Add(_btnLock);
            _toolbarControls.Children.Add(btnClose);

            _titleLabel = new TextBlock
            {
                Text = "⠿ LensaTerjemah",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240)),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.SizeAll
            };

            dock.Children.Add(_toolbarControls);
            dock.Children.Add(_titleLabel);
            _toolbarBorder.Child = dock;
            Grid.SetRow(_toolbarBorder, 0);
            root.Children.Add(_toolbarBorder);

            // === RESIZE HANDLES (hanya aktif di Mode Kotak) ===
            AddResizeThumbs(root);

            Content = root;
        }

        private Border BuildResultPanel()
        {
            Border panel = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(228, 12, 16, 24)),
                CornerRadius = new CornerRadius(0, 0, 4, 4),
                Padding = new Thickness(10, 8, 10, 8),
                Visibility = Visibility.Collapsed
            };

            DockPanel dock = new DockPanel();

            DockPanel header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(header, Dock.Top);

            _btnCopy = MakeToolbarButton("Salin", WpfColor.FromRgb(226, 232, 240), "Salin hasil terjemahan ke clipboard");
            DockPanel.SetDock(_btnCopy, Dock.Right);
            _btnCopy.Click += async (s, e) =>
            {
                if (!string.IsNullOrEmpty(_lastTranslated))
                {
                    try
                    {
                        Clipboard.SetText(_lastTranslated);
                        _btnCopy.Content = "Tersalin ✓";
                        await Task.Delay(1500);
                        _btnCopy.Content = "Salin";
                    }
                    catch { }
                }
            };

            _resultHeader = new TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(125, 211, 252)),
                VerticalAlignment = VerticalAlignment.Center
            };

            header.Children.Add(_btnCopy);
            header.Children.Add(_resultHeader);
            dock.Children.Add(header);

            ScrollViewer scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            StackPanel stack = new StackPanel();
            _resultText = new TextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = WpfBrushes.Transparent,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(248, 250, 252)),
                FontSize = 15,
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(_resultText);

            _originalHeader = new TextBlock
            {
                Text = "Teks Asli (OCR):",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 10, 0, 2)
            };
            _originalText = new TextBlock
            {
                FontSize = 12,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)),
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(_originalHeader);
            stack.Children.Add(_originalText);

            scroll.Content = stack;
            dock.Children.Add(scroll);
            panel.Child = dock;
            return panel;
        }

        private Border BuildErrorPanel()
        {
            Border panel = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(235, 38, 14, 18)),
                CornerRadius = new CornerRadius(0, 0, 4, 4),
                Padding = new Thickness(12, 10, 12, 10),
                Visibility = Visibility.Collapsed
            };

            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel stack = new StackPanel();

            _errorTitle = new TextBlock
            {
                FontWeight = FontWeights.Bold,
                FontSize = 13.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(248, 113, 113)),
                Margin = new Thickness(0, 0, 0, 6)
            };

            _errorDetail = new TextBlock
            {
                FontSize = 12.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(254, 226, 226)),
                TextWrapping = TextWrapping.Wrap
            };

            _btnOpenSettingsFromError = MakeToolbarButton("Buka Pengaturan API Key", WpfColor.FromRgb(125, 211, 252), null);
            _btnOpenSettingsFromError.HorizontalAlignment = HorizontalAlignment.Left;
            _btnOpenSettingsFromError.Margin = new Thickness(0, 10, 0, 0);
            _btnOpenSettingsFromError.Click += (s, e) => OpenSettings();

            stack.Children.Add(_errorTitle);
            stack.Children.Add(_errorDetail);
            stack.Children.Add(_btnOpenSettingsFromError);

            scroll.Content = stack;
            panel.Child = scroll;
            return panel;
        }

        private Border BuildSettingsPanel()
        {
            Border panel = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(246, 15, 20, 30)),
                CornerRadius = new CornerRadius(0, 0, 4, 4),
                Padding = new Thickness(12, 10, 12, 10),
                Visibility = Visibility.Collapsed
            };

            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel stack = new StackPanel();

            stack.Children.Add(new TextBlock
            {
                Text = "Pengaturan LensaTerjemah",
                FontWeight = FontWeights.Bold,
                FontSize = 14,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240)),
                Margin = new Thickness(0, 0, 0, 6)
            });

            stack.Children.Add(new TextBlock
            {
                Text = "Mesin Terjemahan:",
                FontSize = 12,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            _providerCombo = new ComboBox
            {
                Height = 24,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 6)
            };
            _providerCombo.Items.Add("Google AI Studio (Gemini)");
            _providerCombo.Items.Add("Gratis (Tanpa API Key)");
            _providerCombo.Items.Add("DeepL");
            _providerCombo.SelectionChanged += (s, e) => RefreshProviderFields();
            stack.Children.Add(_providerCombo);

            _apiKeyLabel = new TextBlock
            {
                Text = "Google AI Studio API Key (aistudio.google.com):",
                FontSize = 12,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                Margin = new Thickness(0, 0, 0, 4)
            };
            stack.Children.Add(_apiKeyLabel);

            _apiKeyBox = new PasswordBox
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(30, 41, 59)),
                Foreground = WpfBrushes.White,
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105)),
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 0, 6)
            };
            stack.Children.Add(_apiKeyBox);

            _modelRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            _modelRow.Children.Add(new TextBlock
            {
                Text = "Model Gemini: ",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                VerticalAlignment = VerticalAlignment.Center
            });
            _geminiModelBox = new TextBox
            {
                Width = 180,
                Background = new SolidColorBrush(WpfColor.FromRgb(30, 41, 59)),
                Foreground = WpfBrushes.White,
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105)),
                Padding = new Thickness(5, 2, 5, 2),
                FontSize = 11.5
            };
            _modelRow.Children.Add(_geminiModelBox);
            stack.Children.Add(_modelRow);

            _chkShowOriginal = new CheckBox
            {
                Content = "Tampilkan teks asli (OCR) di mode Daftar",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4)
            };
            stack.Children.Add(_chkShowOriginal);

            _chkFullscreenStandby = new CheckBox
            {
                Content = "Mulai otomatis standby layar penuh di System Tray",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4)
            };
            stack.Children.Add(_chkFullscreenStandby);

            _chkDoubleTapT = new CheckBox
            {
                Content = "Aktifkan pintasan T 2× (terjemah) & S 2× (bersihkan) dengan anti salah pencet saat mengetik",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4)
            };
            stack.Children.Add(_chkDoubleTapT);

            _chkAutoFallback429 = new CheckBox
            {
                Content = "Otomatis beralih ke Gratis jika Google AI Studio (Gemini) kena limit (429)",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4)
            };
            stack.Children.Add(_chkAutoFallback429);

            _chkAutoStart = new CheckBox
            {
                Content = "Jalankan otomatis saat Windows nyala (Startup)",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 8)
            };
            stack.Children.Add(_chkAutoStart);

            // Slider Kepekatan Latar Teks
            DockPanel opRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            _opacityValueLabel = new TextBlock
            {
                Text = "57%",
                Width = 42,
                TextAlignment = TextAlignment.Right,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(125, 211, 252))
            };
            DockPanel.SetDock(_opacityValueLabel, Dock.Right);
            TextBlock opLbl = new TextBlock
            {
                Text = "Kepekatan latar teks: ",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(opLbl, Dock.Left);
            _opacitySlider = new Slider
            {
                Minimum = 60,
                Maximum = 245,
                TickFrequency = 5,
                IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center
            };
            _opacitySlider.ValueChanged += (s, e) =>
            {
                _opacityValueLabel.Text = Math.Round((_opacitySlider.Value / 255.0) * 100.0) + "%";
            };
            opRow.Children.Add(_opacityValueLabel);
            opRow.Children.Add(opLbl);
            opRow.Children.Add(_opacitySlider);
            stack.Children.Add(opRow);

            // Slider Skala Ukuran Font
            DockPanel fsRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _fontScaleValueLabel = new TextBlock
            {
                Text = "100%",
                Width = 42,
                TextAlignment = TextAlignment.Right,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(125, 211, 252))
            };
            DockPanel.SetDock(_fontScaleValueLabel, Dock.Right);
            TextBlock fsLbl = new TextBlock
            {
                Text = "Skala ukuran font: ",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(fsLbl, Dock.Left);
            _fontScaleSlider = new Slider
            {
                Minimum = 0.75,
                Maximum = 1.60,
                TickFrequency = 0.05,
                IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center
            };
            _fontScaleSlider.ValueChanged += (s, e) =>
            {
                _fontScaleValueLabel.Text = Math.Round(_fontScaleSlider.Value * 100.0) + "%";
            };
            fsRow.Children.Add(_fontScaleValueLabel);
            fsRow.Children.Add(fsLbl);
            fsRow.Children.Add(_fontScaleSlider);
            stack.Children.Add(fsRow);

            StackPanel btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            Button btnSave = MakeToolbarButton("Simpan", WpfColor.FromRgb(125, 211, 252), null);
            btnSave.Click += (s, e) =>
            {
                string prov = SelectedProviderCode();
                _config.provider = prov;
                if (prov == "gemini")
                {
                    _config.gemini_api_key = (_apiKeyBox.Password ?? "").Trim();
                    string m = (_geminiModelBox.Text ?? "").Trim();
                    _config.gemini_model = m.Length == 0 ? "gemini-flash-latest" : m;
                }
                else if (prov == "deepl")
                {
                    _config.deepl_api_key = (_apiKeyBox.Password ?? "").Trim();
                }
                _config.show_original_text = _chkShowOriginal.IsChecked == true;
                _config.start_fullscreen_standby = _chkFullscreenStandby.IsChecked == true;
                _config.double_tap_t_enabled = _chkDoubleTapT.IsChecked == true;
                _config.auto_fallback_on_429 = _chkAutoFallback429.IsChecked == true;
                _config.overlay_opacity = (int)Math.Round(_opacitySlider.Value);
                _config.font_scale = Math.Round(_fontScaleSlider.Value, 2);

                string startupErr;
                bool startupOk = Win32Helper.SetAutoStart(_chkAutoStart.IsChecked == true, out startupErr);

                string err;
                if (ConfigManager.Save(_config, _configPath, out err) && startupOk)
                {
                    _settingsFeedback.Text = "✓ Konfigurasi tersimpan.";
                    _settingsFeedback.Foreground = new SolidColorBrush(WpfColor.FromRgb(134, 239, 172));
                    UpdateIdleStatusBadge();
                }
                else
                {
                    _settingsFeedback.Text = "⚠ " + (err ?? startupErr);
                    _settingsFeedback.Foreground = new SolidColorBrush(WpfColor.FromRgb(252, 165, 165));
                }
            };

            Button btnOpenFolder = MakeToolbarButton("Buka Folder Config", WpfColor.FromRgb(226, 232, 240), null);
            btnOpenFolder.Click += (s, e) =>
            {
                string dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    try { Process.Start("explorer.exe", dir); } catch { }
                }
            };

            Button btnCloseSettings = MakeToolbarButton("Tutup", WpfColor.FromRgb(226, 232, 240), null);
            btnCloseSettings.Click += (s, e) => DismissOrIdle();

            btnRow.Children.Add(btnSave);
            btnRow.Children.Add(btnOpenFolder);
            btnRow.Children.Add(btnCloseSettings);
            stack.Children.Add(btnRow);

            _settingsFeedback = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) };
            stack.Children.Add(_settingsFeedback);

            _ocrLangsInfo = new TextBlock
            {
                FontSize = 11,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)),
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(_ocrLangsInfo);

            _configPathInfo = new TextBlock
            {
                FontSize = 10.5,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            stack.Children.Add(_configPathInfo);

            stack.Children.Add(new TextBlock
            {
                Text = "Pintasan global: T 2× (Layar Penuh) • S 2× (Bersihkan) • Ctrl+Shift+S (Pilih Area) • Ctrl+Shift+T • Esc",
                FontSize = 11,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });

            scroll.Content = stack;
            panel.Child = scroll;
            return panel;
        }

        private Canvas BuildSnipCanvas()
        {
            Canvas canvas = new Canvas
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(85, 8, 12, 22)),
                Cursor = Cursors.Cross,
                Visibility = Visibility.Collapsed
            };

            _snipSelectionBox = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(25, 56, 189, 248)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(2),
                Visibility = Visibility.Collapsed
            };
            canvas.Children.Add(_snipSelectionBox);

            _snipHintBanner = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(230, 15, 23, 42)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 6, 14, 6),
                Child = new TextBlock
                {
                    Text = "Seret mouse untuk memilih area yang ingin diterjemahkan (Esc untuk batal)",
                    Foreground = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240)),
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold
                }
            };
            canvas.Children.Add(_snipHintBanner);

            canvas.MouseLeftButtonDown += (s, e) =>
            {
                if (!_isSnipping) return;
                _isDraggingSnip = true;
                _snipStart = e.GetPosition(canvas);
                Canvas.SetLeft(_snipSelectionBox, _snipStart.X);
                Canvas.SetTop(_snipSelectionBox, _snipStart.Y);
                _snipSelectionBox.Width = 0;
                _snipSelectionBox.Height = 0;
                _snipSelectionBox.Visibility = Visibility.Visible;
                canvas.CaptureMouse();
            };

            canvas.MouseMove += (s, e) =>
            {
                if (!_isDraggingSnip) return;
                WpfPoint cur = e.GetPosition(canvas);
                double x = Math.Min(_snipStart.X, cur.X);
                double y = Math.Min(_snipStart.Y, cur.Y);
                double w = Math.Abs(cur.X - _snipStart.X);
                double h = Math.Abs(cur.Y - _snipStart.Y);
                Canvas.SetLeft(_snipSelectionBox, x);
                Canvas.SetTop(_snipSelectionBox, y);
                _snipSelectionBox.Width = w;
                _snipSelectionBox.Height = h;
            };

            canvas.MouseLeftButtonUp += (s, e) =>
            {
                if (!_isDraggingSnip) return;
                _isDraggingSnip = false;
                canvas.ReleaseMouseCapture();

                WpfPoint cur = e.GetPosition(canvas);
                double rx = Math.Min(_snipStart.X, cur.X);
                double ry = Math.Min(_snipStart.Y, cur.Y);
                double rw = Math.Abs(cur.X - _snipStart.X);
                double rh = Math.Abs(cur.Y - _snipStart.Y);

                _isSnipping = false;
                _snipCanvas.Visibility = Visibility.Collapsed;
                _snipSelectionBox.Visibility = Visibility.Collapsed;
                _toolbarBorder.Visibility = Visibility.Visible;

                if (rw < 12 || rh < 12)
                {
                    DismissOrIdle();
                    return;
                }

                double dpi = GetDpiScale();
                PhysicalRect snipPx = new PhysicalRect
                {
                    X = _snipMonitorRect.X + (int)Math.Round(rx * dpi),
                    Y = _snipMonitorRect.Y + (int)Math.Round(ry * dpi),
                    Width = Math.Max(1, (int)Math.Round(rw * dpi)),
                    Height = Math.Max(1, (int)Math.Round(rh * dpi))
                };

                RunTranslateForRect(snipPx, rx, ry);
            };

            return canvas;
        }

        private void StartSnipMode()
        {
            if (_isProcessing || _hwnd == IntPtr.Zero) return;

            if (!_fullscreenMode)
            {
                _savedBoxLeft = Left;
                _savedBoxTop = Top;
                _savedBoxWidth = Width;
                _savedBoxHeight = Height;
                _fullscreenMode = true;
                ShowInTaskbar = false;
                ApplyModeVisuals();
            }

            SetLockMode(false);
            _isStandby = false;
            _isSnipping = true;
            _isDraggingSnip = false;

            _snipMonitorRect = Win32Helper.GetActiveMonitorRectPx();
            Win32Helper.MoveWindowPhysical(_hwnd, _snipMonitorRect);
            HideAllPanels();
            _statusBadge.Visibility = Visibility.Collapsed;
            _toolbarBorder.Visibility = Visibility.Collapsed;

            Show();
            Activate();

            double dpi = GetDpiScale();
            double monDipW = _snipMonitorRect.Width / dpi;
            Canvas.SetLeft(_snipHintBanner, Math.Max(20, (monDipW - 440) * 0.5));
            Canvas.SetTop(_snipHintBanner, 18);

            _snipSelectionBox.Visibility = Visibility.Collapsed;
            _snipCanvas.Visibility = Visibility.Visible;
        }

        private void AddResizeThumbs(Grid root)
        {
            // Sisi kanan, bawah, kiri, dan sudut kanan-bawah
            AddThumb(root, HorizontalAlignment.Right, VerticalAlignment.Stretch, 6, double.NaN, Cursors.SizeWE, (dx, dy) =>
            {
                Width = Math.Max(MinWidth, Width + dx);
            });
            AddThumb(root, HorizontalAlignment.Left, VerticalAlignment.Stretch, 6, double.NaN, Cursors.SizeWE, (dx, dy) =>
            {
                double nextW = Math.Max(MinWidth, Width - dx);
                Left += (Width - nextW);
                Width = nextW;
            });
            AddThumb(root, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, 6, Cursors.SizeNS, (dx, dy) =>
            {
                Height = Math.Max(MinHeight, Height + dy);
            });
            AddThumb(root, HorizontalAlignment.Right, VerticalAlignment.Bottom, 14, 14, Cursors.SizeNWSE, (dx, dy) =>
            {
                Width = Math.Max(MinWidth, Width + dx);
                Height = Math.Max(MinHeight, Height + dy);
            });
            AddThumb(root, HorizontalAlignment.Left, VerticalAlignment.Bottom, 14, 14, Cursors.SizeNESW, (dx, dy) =>
            {
                double nextW = Math.Max(MinWidth, Width - dx);
                Left += (Width - nextW);
                Width = nextW;
                Height = Math.Max(MinHeight, Height + dy);
            });
        }

        private void AddThumb(Grid root, HorizontalAlignment hAlign, VerticalAlignment vAlign, double w, double h, Cursor cursor, Action<double, double> onDelta)
        {
            Thumb t = new Thumb
            {
                HorizontalAlignment = hAlign,
                VerticalAlignment = vAlign,
                Cursor = cursor,
                Opacity = 0.01
            };
            if (!double.IsNaN(w)) t.Width = w;
            if (!double.IsNaN(h)) t.Height = h;

            Grid.SetRowSpan(t, 2);
            t.DragDelta += (s, e) =>
            {
                if (!_clickThrough)
                    onDelta(e.HorizontalChange, e.VerticalChange);
            };
            _resizeThumbs.Add(t);
            root.Children.Add(t);
        }

        private ComboBox MakeCombo(LangOption[] items, double width)
        {
            ComboBox cb = new ComboBox
            {
                Width = width,
                Height = 22,
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center,
                ItemsSource = items,
                Margin = new Thickness(0, 0, 2, 0)
            };
            return cb;
        }

        private Button MakeToolbarButton(string text, WpfColor fg, string tooltip)
        {
            Button btn = new Button
            {
                Content = text,
                Foreground = new SolidColorBrush(fg),
                Background = new SolidColorBrush(WpfColor.FromRgb(30, 41, 59)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(3, 0, 0, 0),
                FontSize = 11,
                Cursor = Cursors.Hand
            };
            if (!string.IsNullOrEmpty(tooltip))
                btn.ToolTip = tooltip;
            return btn;
        }

        private void ApplyConfigToUi()
        {
            _srcCombo.SelectedItem = FindLang(SourceLangs, _config.source_lang) ?? SourceLangs[1];
            _dstCombo.SelectedItem = FindLang(TargetLangs, _config.target_lang) ?? TargetLangs[0];
        }

        private LangOption FindLang(LangOption[] list, string code)
        {
            foreach (LangOption item in list)
            {
                if (string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase))
                    return item;
            }
            return null;
        }

        private void SaveLangPrefs()
        {
            LangOption src = _srcCombo.SelectedItem as LangOption;
            LangOption dst = _dstCombo.SelectedItem as LangOption;
            if (src != null) _config.source_lang = src.Code;
            if (dst != null) _config.target_lang = dst.Code;
            string err;
            ConfigManager.Save(_config, _configPath, out err);
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            if (_hwndSource != null)
            {
                _hwndSource.AddHook(WndProc);
            }

            // 1. Terapkan WDA_EXCLUDEFROMCAPTURE agar overlay tidak ikut tertangkap
            string wdaErr;
            if (!Win32Helper.ExcludeFromCapture(_hwnd, out wdaErr))
            {
                _statusBadgeText.Text = "⚠ " + wdaErr;
            }

            // 2. Daftarkan hotkey global Ctrl+Shift+T, Ctrl+Shift+L & Ctrl+Shift+S (Pilih Area)
            uint mods = Win32Helper.MOD_CONTROL | Win32Helper.MOD_SHIFT | Win32Helper.MOD_NOREPEAT;
            bool okT = Win32Helper.RegisterHotKey(_hwnd, Win32Helper.HOTKEY_TRANSLATE_ID, mods, Win32Helper.VK_T);
            bool okL = Win32Helper.RegisterHotKey(_hwnd, Win32Helper.HOTKEY_LOCK_ID, mods, Win32Helper.VK_L);
            bool okS = Win32Helper.RegisterHotKey(_hwnd, Win32Helper.HOTKEY_SNIP_ID, mods, Win32Helper.VK_S);
            if (!okT || !okL || !okS)
            {
                _statusBadgeText.Text = "⚠ Sebagian hotkey global sudah dipakai aplikasi lain.";
            }

            // 3. Pasang keyboard hook ringan untuk deteksi tekan tombol T dua kali (T+T)
            InstallDoubleTapTHook();

            // 4. Pasang ikon System Tray
            SetupTrayIcon();
            UpdateIdleStatusBadge();
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (_fullscreenMode)
            {
                EnterStandby();
                if (_trayIcon != null)
                {
                    _trayIcon.BalloonTipTitle = "LensaTerjemah Aktif";
                    _trayIcon.BalloonTipText = "Standby layar penuh siap! Tekan T 2× untuk terjemahkan, tekan S 2× untuk membersihkan.";
                    _trayIcon.ShowBalloonTip(3500);
                }
            }
        }

        private void InstallDoubleTapTHook()
        {
            _keyboardProc = KeyboardHookCallback;
            using (Process curProc = Process.GetCurrentProcess())
            using (ProcessModule curMod = curProc.MainModule)
            {
                IntPtr hMod = Win32Helper.GetModuleHandle(curMod != null ? curMod.ModuleName : null);
                _keyboardHook = Win32Helper.SetWindowsHookEx(Win32Helper.WH_KEYBOARD_LL, _keyboardProc, hMod, 0);
            }
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _config.double_tap_t_enabled)
            {
                int msg = wParam.ToInt32();
                int vkCode = Marshal.ReadInt32(lParam);

                if (msg == Win32Helper.WM_KEYUP || msg == Win32Helper.WM_SYSKEYUP)
                {
                    if (vkCode == (int)Win32Helper.VK_T)
                        _tKeyDown = false;
                    else if (vkCode == (int)Win32Helper.VK_S)
                        _sKeyDown = false;
                }
                else if (msg == Win32Helper.WM_KEYDOWN || msg == Win32Helper.WM_SYSKEYDOWN)
                {
                    if (vkCode == (int)Win32Helper.VK_T)
                    {
                        _lastSTapTick = 0;
                        // Abaikan auto-repeat saat tombol ditahan, dan abaikan jika Ctrl/Alt/Win sedang ditekan
                        if (!_tKeyDown && !Win32Helper.IsModifierHeld())
                        {
                            _tKeyDown = true;
                            long now = Environment.TickCount;
                            long diff = unchecked(now - _lastTTapTick);
                            if (_lastTTapTick != 0 && diff >= 0 && diff <= 360)
                            {
                                _lastTTapTick = 0;
                                Dispatcher.BeginInvoke(new Action(OnDoubleTapT));
                            }
                            else
                            {
                                // Anti salah pencet saat mengetik kata seperti "letter" / "setting":
                                // Tap pertama hanya dicatat jika tidak ada tombol lain dalam 250 ms terakhir.
                                long sinceOther = unchecked(now - _lastOtherKeyTick);
                                if (_lastOtherKeyTick == 0 || sinceOther >= 250)
                                    _lastTTapTick = now;
                                else
                                    _lastTTapTick = 0;
                            }
                        }
                    }
                    else if (vkCode == (int)Win32Helper.VK_S)
                    {
                        _lastTTapTick = 0;
                        if (!_sKeyDown && !Win32Helper.IsModifierHeld())
                        {
                            _sKeyDown = true;
                            long now = Environment.TickCount;
                            long diff = unchecked(now - _lastSTapTick);
                            if (_lastSTapTick != 0 && diff >= 0 && diff <= 360)
                            {
                                _lastSTapTick = 0;
                                Dispatcher.BeginInvoke(new Action(OnDoubleTapS));
                            }
                            else
                            {
                                // Saat hasil terjemahan sedang tampil, S 2× selalu langsung siap;
                                // saat standby/mengetik biasa, lindungi dari kata seperti "class" / "pass".
                                long sinceOther = unchecked(now - _lastOtherKeyTick);
                                if (!_isStandby || _lastOtherKeyTick == 0 || sinceOther >= 250)
                                    _lastSTapTick = now;
                                else
                                    _lastSTapTick = 0;
                            }
                        }
                    }
                    else
                    {
                        // Tombol lain ditekan -> catat waktu ketikan & reset timer double-tap
                        _lastOtherKeyTick = Environment.TickCount;
                        _lastTTapTick = 0;
                        _lastSTapTick = 0;
                    }
                }
            }

            return Win32Helper.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        private void OnDoubleTapT()
        {
            if (_isProcessing) return;

            if (!_fullscreenMode)
            {
                SwitchOverlayMode(true);
            }
            TriggerFullscreenTranslate();
        }

        private void OnDoubleTapS()
        {
            if (_isProcessing) return;

            if (_fullscreenMode && !_isStandby)
            {
                EnterStandby();
            }
            else if (!_fullscreenMode)
            {
                ShowIdle();
            }
        }

        private void SetupTrayIcon()
        {
            _trayIconBitmap = Win32Helper.CreateTrayIcon();
            _trayIcon = new Forms.NotifyIcon
            {
                Icon = _trayIconBitmap,
                Text = "LensaTerjemah (Tekan T 2× untuk terjemah layar penuh)",
                Visible = true
            };

            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Terjemah Layar Penuh (T 2×)", null, (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_fullscreenMode) SwitchOverlayMode(true);
                TriggerFullscreenTranslate();
            })));
            menu.Items.Add("Pilih Area Cepat / Snip (Ctrl+Shift+S)", null, (s, e) => Dispatcher.BeginInvoke(new Action(StartSnipMode)));
            menu.Items.Add("Tampilkan Mode Kotak (Geser/Resize)", null, (s, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                SwitchOverlayMode(false);
            })));
            menu.Items.Add("Mode Kunci / Klik Tembus (Ctrl+Shift+L)", null, (s, e) => Dispatcher.BeginInvoke(new Action(() => SetLockMode(!_clickThrough))));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Pengaturan...", null, (s, e) => Dispatcher.BeginInvoke(new Action(OpenSettings)));
            menu.Items.Add("Keluar", null, (s, e) => Dispatcher.BeginInvoke(new Action(Close)));

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new Action(OpenSettings));
                }
            };
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32Helper.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == Win32Helper.HOTKEY_TRANSLATE_ID)
                {
                    TriggerTranslate();
                    handled = true;
                }
                else if (id == Win32Helper.HOTKEY_LOCK_ID)
                {
                    SetLockMode(!_clickThrough);
                    handled = true;
                }
                else if (id == Win32Helper.HOTKEY_SNIP_ID)
                {
                    StartSnipMode();
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !_isProcessing)
            {
                DismissOrIdle();
            }
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_keyboardHook != IntPtr.Zero)
            {
                Win32Helper.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
            if (_hwnd != IntPtr.Zero)
            {
                Win32Helper.UnregisterHotKey(_hwnd, Win32Helper.HOTKEY_TRANSLATE_ID);
                Win32Helper.UnregisterHotKey(_hwnd, Win32Helper.HOTKEY_LOCK_ID);
                Win32Helper.UnregisterHotKey(_hwnd, Win32Helper.HOTKEY_SNIP_ID);
            }
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
            }
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_trayIconBitmap != null)
            {
                _trayIconBitmap.Dispose();
                _trayIconBitmap = null;
            }
        }

        private void SetLockMode(bool locked)
        {
            _clickThrough = locked;
            if (_hwnd != IntPtr.Zero)
            {
                Win32Helper.SetClickThrough(_hwnd, locked);
            }

            if (locked && _settingsPanel.Visibility == Visibility.Visible)
            {
                ShowIdle();
            }

            _toolbarControls.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
            _titleLabel.Text = locked
                ? "🔒 TERKUNCI — Ctrl+Shift+L buka | Ctrl+Shift+T terjemah"
                : "⠿ LensaTerjemah";
            _titleLabel.Foreground = new SolidColorBrush(locked
                ? WpfColor.FromRgb(251, 191, 36)
                : WpfColor.FromRgb(226, 232, 240));
            _toolbarBorder.Background = new SolidColorBrush(locked
                ? WpfColor.FromArgb(175, 24, 24, 28)
                : WpfColor.FromArgb(235, 15, 23, 42));
            _frameBorder.BorderBrush = new SolidColorBrush(locked
                ? WpfColor.FromArgb(190, 245, 158, 11)
                : WpfColor.FromArgb(225, 56, 189, 248));

            foreach (Thumb t in _resizeThumbs)
            {
                t.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        private void HideAllPanels()
        {
            _isSnipping = false;
            _isDraggingSnip = false;
            _snipCanvas.Visibility = Visibility.Collapsed;
            _snipSelectionBox.Visibility = Visibility.Collapsed;
            _toolbarBorder.Visibility = Visibility.Visible;
            _inPlaceCanvas.Visibility = Visibility.Collapsed;
            _inPlaceCanvas.Children.Clear();
            _loadingPanel.Visibility = Visibility.Collapsed;
            _resultPanel.Visibility = Visibility.Collapsed;
            _errorPanel.Visibility = Visibility.Collapsed;
            _settingsPanel.Visibility = Visibility.Collapsed;
        }

        private void ShowIdle()
        {
            HideAllPanels();
            _statusBadge.Visibility = Visibility.Visible;
            _btnClear.Visibility = Visibility.Collapsed;
            _btnViewMode.Visibility = Visibility.Collapsed;
            UpdateIdleStatusBadge();
        }

        private void ToggleViewMode()
        {
            _inPlaceMode = !_inPlaceMode;
            _btnViewMode.Content = _inPlaceMode ? "Daftar" : "Posisi";
            if (_inPlaceMode && _lastBlocks.Count > 0)
            {
                _resultPanel.Visibility = Visibility.Collapsed;
                RenderInPlaceBlocks();
                _inPlaceCanvas.Visibility = Visibility.Visible;
                _statusBadge.Visibility = Visibility.Visible;
            }
            else
            {
                _inPlaceCanvas.Visibility = Visibility.Collapsed;
                _statusBadge.Visibility = Visibility.Collapsed;
                _resultPanel.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// Menggambar setiap blok hasil terjemahan tepat di atas koordinat teks aslinya (gaya Google Lens).
        /// </summary>
        private void RenderInPlaceBlocks()
        {
            _inPlaceCanvas.Children.Clear();

            double dpi = _lastCaptureDpi > 0 ? _lastCaptureDpi : 1.0;
            double canvasW = Math.Max(100, _frameBorder.ActualWidth - 4);
            double canvasH = Math.Max(60, _frameBorder.ActualHeight - 4);

            // Simpan kotak yang sudah ditempatkan agar tidak pernah ada 2 box saling tindih
            List<Rect> placedRects = new List<Rect>();

            for (int i = 0; i < _lastBlocks.Count; i++)
            {
                OcrBlock blk = _lastBlocks[i];
                string trText = i < _lastTranslatedBlocks.Count ? _lastTranslatedBlocks[i] : "";
                if (string.IsNullOrWhiteSpace(trText)) continue;

                // Konversi koordinat piksel fisik hasil OCR ke DIP WPF sesuai skala DPI layar + offset Snip
                double x = Math.Max(0, _lastRenderOffsetX + (blk.X / dpi) - 2.0);
                double y = Math.Max(0, _lastRenderOffsetY + (blk.Y / dpi) - 2.0);
                double w = (blk.Width / dpi) + 6.0;
                double h = (blk.Height / dpi) + 2.0;
                double lineH = blk.LineHeight / dpi;

                // 1. Hitung batas ruang kosong di kanan sampai blok tetangga pada baris yang sama
                double rightLimit = canvasW - 4.0;
                for (int j = 0; j < _lastBlocks.Count; j++)
                {
                    if (j == i) continue;
                    OcrBlock other = _lastBlocks[j];
                    double ox = _lastRenderOffsetX + (other.X / dpi) - 2.0;
                    double oy = _lastRenderOffsetY + (other.Y / dpi) - 2.0;
                    double oh = (other.Height / dpi) + 2.0;

                    bool sameRow = (oy < y + h) && (oy + oh > y);
                    if (sameRow && ox > x + 4.0 && ox - 3.0 < rightLimit)
                    {
                        rightLimit = ox - 3.0;
                    }
                }

                double availW = Math.Max(48.0, rightLimit - x);
                double targetMaxW = blk.LineCount > 1
                    ? Math.Min(availW, Math.Max(60.0, w + 14.0))
                    : availW;

                // 2. Hitung batas ruang vertikal sampai blok tepat di bawahnya
                double bottomLimit = canvasH - 4.0;
                for (int j = 0; j < _lastBlocks.Count; j++)
                {
                    if (j == i) continue;
                    OcrBlock other = _lastBlocks[j];
                    double ox = _lastRenderOffsetX + (other.X / dpi) - 2.0;
                    double oy = _lastRenderOffsetY + (other.Y / dpi) - 2.0;
                    double ow = (other.Width / dpi) + 6.0;

                    bool horizOverlap = (ox < x + targetMaxW) && (ox + ow > x);
                    if (horizOverlap && oy >= y + h * 0.5 && oy - 2.0 < bottomLimit)
                    {
                        bottomLimit = oy - 2.0;
                    }
                }
                double maxAllowedH = Math.Max(16.0, bottomLimit - y);

                double fontScale = Math.Max(0.75, Math.Min(1.60, _config.font_scale));
                double fontSize = Math.Max(10.5, Math.Min(36.0, lineH * 0.95 * fontScale));
                byte pillAlpha = (byte)Math.Max(60, Math.Min(245, _config.overlay_opacity));

                TextBox tb = new TextBox
                {
                    Text = trText,
                    IsReadOnly = true,
                    IsReadOnlyCaretVisible = false,
                    Background = WpfBrushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0),
                    Margin = new Thickness(0),
                    Foreground = new SolidColorBrush(WpfColor.FromRgb(250, 252, 255)),
                    SelectionBrush = new SolidColorBrush(WpfColor.FromRgb(56, 189, 248)),
                    SelectionOpacity = 0.45,
                    FontSize = fontSize,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Cursor = Cursors.IBeam,
                    Effect = new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 2.5,
                        ShadowDepth = 1,
                        Opacity = 0.85
                    }
                };
                TextBlock.SetLineStackingStrategy(tb, LineStackingStrategy.BlockLineHeight);
                TextBlock.SetLineHeight(tb, fontSize * 1.12);

                Border pill = new Border
                {
                    Background = new SolidColorBrush(WpfColor.FromArgb(pillAlpha, 10, 15, 28)),
                    BorderBrush = new SolidColorBrush(WpfColor.FromArgb(90, 56, 189, 248)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 1, 4, 1),
                    MinWidth = Math.Min(w, targetMaxW),
                    MaxWidth = targetMaxW,
                    ToolTip = "Asli: " + blk.Text + "\n(Blok sebagian teks lalu Ctrl+C / klik kanan → Copy)",
                    Child = tb
                };

                // 3. Auto-fit ukuran font: jika tinggi terukur melebihi ruang ke blok bawahnya, kecilkan bertahap
                pill.Measure(new System.Windows.Size(targetMaxW, double.PositiveInfinity));
                while (pill.DesiredSize.Height > maxAllowedH && fontSize > 9.5)
                {
                    fontSize = Math.Max(9.5, fontSize - 1.0);
                    tb.FontSize = fontSize;
                    TextBlock.SetLineHeight(tb, fontSize * 1.12);
                    pill.Measure(new System.Windows.Size(targetMaxW, double.PositiveInfinity));
                }

                double measuredW = Math.Min(targetMaxW, Math.Max(pill.DesiredSize.Width, Math.Min(w, targetMaxW)));
                double measuredH = pill.DesiredSize.Height;

                // 4. Jaminan anti-tindih: geser ke bawah jika masih menyentuh box yang sudah terpasang
                bool shifted = true;
                int guard = 0;
                while (shifted && guard < 12)
                {
                    shifted = false;
                    guard++;
                    foreach (Rect prev in placedRects)
                    {
                        bool overlapX = (x < prev.Right - 1.0) && (x + measuredW > prev.Left + 1.0);
                        bool overlapY = (y < prev.Bottom + 2.0) && (y + measuredH > prev.Top);
                        if (overlapX && overlapY)
                        {
                            y = prev.Bottom + 2.0;
                            shifted = true;
                        }
                    }
                }

                placedRects.Add(new Rect(x, y, measuredW, measuredH));

                Canvas.SetLeft(pill, x);
                Canvas.SetTop(pill, y);
                _inPlaceCanvas.Children.Add(pill);
            }
        }

        private string SelectedProviderCode()
        {
            if (_providerCombo.SelectedIndex == 1) return "google_free";
            if (_providerCombo.SelectedIndex == 2) return "deepl";
            return "gemini";
        }

        private void RefreshProviderFields()
        {
            string prov = SelectedProviderCode();
            if (prov == "google_free")
            {
                _apiKeyLabel.Visibility = Visibility.Collapsed;
                _apiKeyBox.Visibility = Visibility.Collapsed;
                _modelRow.Visibility = Visibility.Collapsed;
            }
            else if (prov == "deepl")
            {
                _apiKeyLabel.Text = "DeepL API Key (akun Free berakhiran ':fx'):";
                _apiKeyLabel.Visibility = Visibility.Visible;
                _apiKeyBox.Visibility = Visibility.Visible;
                _apiKeyBox.Password = _config.deepl_api_key ?? "";
                _modelRow.Visibility = Visibility.Collapsed;
            }
            else
            {
                _apiKeyLabel.Text = "Google AI Studio API Key (aistudio.google.com/apikey):";
                _apiKeyLabel.Visibility = Visibility.Visible;
                _apiKeyBox.Visibility = Visibility.Visible;
                _apiKeyBox.Password = _config.gemini_api_key ?? "";
                _geminiModelBox.Text = string.IsNullOrWhiteSpace(_config.gemini_model) ? "gemini-2.5-flash" : _config.gemini_model;
                _modelRow.Visibility = Visibility.Visible;
            }
        }

        private bool IsActiveApiKeyMissing()
        {
            string prov = (_config.provider ?? "gemini").ToLowerInvariant();
            if (prov == "google_free") return false;
            if (prov == "deepl") return string.IsNullOrWhiteSpace(_config.deepl_api_key);
            return string.IsNullOrWhiteSpace(_config.gemini_api_key);
        }

        private void ApplyModeVisuals()
        {
            if (_fullscreenMode)
            {
                // Di Mode Layar Penuh: Canvas mengisi penuh dari Y=0 tanpa border biru,
                // toolbar mengambang ringkas di tengah atas layar.
                _toolbarRowDef.Height = new GridLength(0);
                Grid.SetRow(_toolbarBorder, 1);
                _toolbarBorder.HorizontalAlignment = HorizontalAlignment.Center;
                _toolbarBorder.VerticalAlignment = VerticalAlignment.Top;
                _toolbarBorder.CornerRadius = new CornerRadius(0, 0, 8, 8);
                _frameBorder.BorderThickness = new Thickness(0);
                _frameBorder.CornerRadius = new CornerRadius(0);
                _btnModeSwitch.Content = "Kotak";
                _btnLock.Visibility = Visibility.Collapsed;
                _titleLabel.Text = "LensaTerjemah";
                _titleLabel.Cursor = Cursors.Arrow;
                _settingsPanel.HorizontalAlignment = HorizontalAlignment.Center;
                _settingsPanel.VerticalAlignment = VerticalAlignment.Center;
                _settingsPanel.MaxWidth = 520;
                _settingsPanel.MaxHeight = 460;
                _errorPanel.HorizontalAlignment = HorizontalAlignment.Center;
                _errorPanel.VerticalAlignment = VerticalAlignment.Center;
                _errorPanel.MaxWidth = 520;
                _resultPanel.Margin = new Thickness(40, 42, 40, 40);

                foreach (Thumb t in _resizeThumbs) t.Visibility = Visibility.Collapsed;
            }
            else
            {
                _toolbarRowDef.Height = new GridLength(ToolbarHeight);
                Grid.SetRow(_toolbarBorder, 0);
                _toolbarBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
                _toolbarBorder.VerticalAlignment = VerticalAlignment.Stretch;
                _toolbarBorder.CornerRadius = new CornerRadius(6, 6, 0, 0);
                _frameBorder.BorderThickness = new Thickness(2);
                _frameBorder.CornerRadius = new CornerRadius(0, 0, 6, 6);
                _btnModeSwitch.Content = "Penuh";
                _btnLock.Visibility = Visibility.Visible;
                _titleLabel.Text = "⠿ LensaTerjemah";
                _titleLabel.Cursor = Cursors.SizeAll;
                _settingsPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
                _settingsPanel.VerticalAlignment = VerticalAlignment.Stretch;
                _settingsPanel.MaxWidth = double.PositiveInfinity;
                _settingsPanel.MaxHeight = double.PositiveInfinity;
                _errorPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
                _errorPanel.VerticalAlignment = VerticalAlignment.Stretch;
                _errorPanel.MaxWidth = double.PositiveInfinity;
                _resultPanel.Margin = new Thickness(0);

                foreach (Thumb t in _resizeThumbs) t.Visibility = _clickThrough ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        private void SwitchOverlayMode(bool toFullscreen)
        {
            if (!toFullscreen && _fullscreenMode)
            {
                _fullscreenMode = false;
                _isStandby = false;
                ShowInTaskbar = true;
                ApplyModeVisuals();
                Left = _savedBoxLeft;
                Top = _savedBoxTop;
                Width = _savedBoxWidth;
                Height = _savedBoxHeight;
                Show();
                ShowIdle();
                Activate();
            }
            else if (toFullscreen && !_fullscreenMode)
            {
                _savedBoxLeft = Left;
                _savedBoxTop = Top;
                _savedBoxWidth = Width;
                _savedBoxHeight = Height;
                _fullscreenMode = true;
                ShowInTaskbar = false;
                ApplyModeVisuals();
                EnterStandby();
            }
        }

        private void EnterStandby()
        {
            _isStandby = true;
            HideAllPanels();
            _btnClear.Visibility = Visibility.Collapsed;
            _btnViewMode.Visibility = Visibility.Collapsed;
            Hide();
        }

        private void DismissOrIdle()
        {
            if (_fullscreenMode)
                EnterStandby();
            else
                ShowIdle();
        }

        private void OpenSettings()
        {
            SetLockMode(false);
            if (_isStandby)
            {
                _isStandby = false;
                if (_fullscreenMode && _hwnd != IntPtr.Zero)
                {
                    Win32Helper.MoveWindowPhysical(_hwnd, Win32Helper.GetActiveMonitorRectPx());
                }
                Show();
            }

            HideAllPanels();
            _statusBadge.Visibility = Visibility.Collapsed;
            _btnClear.Visibility = Visibility.Visible;

            string prov = (_config.provider ?? "gemini").ToLowerInvariant();
            _providerCombo.SelectedIndex = prov == "google_free" ? 1 : (prov == "deepl" ? 2 : 0);
            RefreshProviderFields();

            _chkShowOriginal.IsChecked = _config.show_original_text;
            _chkFullscreenStandby.IsChecked = _config.start_fullscreen_standby;
            _chkDoubleTapT.IsChecked = _config.double_tap_t_enabled;
            _chkAutoFallback429.IsChecked = _config.auto_fallback_on_429;
            _chkAutoStart.IsChecked = Win32Helper.IsAutoStartEnabled();
            _opacitySlider.Value = Math.Max(60, Math.Min(245, _config.overlay_opacity));
            _opacityValueLabel.Text = Math.Round((_opacitySlider.Value / 255.0) * 100.0) + "%";
            _fontScaleSlider.Value = Math.Max(0.75, Math.Min(1.60, _config.font_scale));
            _fontScaleValueLabel.Text = Math.Round(_fontScaleSlider.Value * 100.0) + "%";
            _settingsFeedback.Text = "";

            List<string> langs = OcrService.GetInstalledLanguageTags();
            _ocrLangsInfo.Text = "Bahasa OCR Windows terpasang: " +
                (langs.Count == 0 ? "(tidak terdeteksi)" : string.Join(", ", langs));
            _configPathInfo.Text = "File konfigurasi: " + _configPath;

            _settingsPanel.Visibility = Visibility.Visible;
            Activate();
        }

        private void ShowError(string title, string detail, bool showSettingsBtn)
        {
            HideAllPanels();
            _statusBadge.Visibility = Visibility.Collapsed;
            _btnClear.Visibility = Visibility.Visible;
            _errorTitle.Text = "⚠ " + title;
            _errorDetail.Text = detail;
            _btnOpenSettingsFromError.Visibility = (showSettingsBtn && !_clickThrough)
                ? Visibility.Visible
                : Visibility.Collapsed;
            _errorPanel.Visibility = Visibility.Visible;
        }

        private double GetDpiScale()
        {
            PresentationSource src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                return src.CompositionTarget.TransformToDevice.M11;
            }
            return 1.0;
        }

        private void UpdateIdleStatusBadge()
        {
            if (_hwnd == IntPtr.Zero) return;

            double dpi = GetDpiScale();
            int insetPx = (int)Math.Round(ToolbarHeight * dpi);
            PhysicalRect? rect = Win32Helper.GetCaptureRectPx(_hwnd, insetPx);

            if (IsActiveApiKeyMissing())
            {
                _statusBadgeText.Text = "Ctrl+Shift+T: Terjemah | Ctrl+Shift+L: Kunci | ⚠ API key belum diisi (klik ⚙)";
                _statusBadgeText.Foreground = new SolidColorBrush(WpfColor.FromRgb(253, 224, 71));
            }
            else if (rect.HasValue)
            {
                string provLabel = _config.provider == "google_free" ? "Gratis" : (_config.provider == "deepl" ? "DeepL" : "Gemini");
                _statusBadgeText.Text = string.Format(
                    "[{0}] Ctrl+Shift+T: Terjemah | Ctrl+Shift+L: Kunci | {1}×{2} px (DPI {3:0}%)",
                    provLabel, rect.Value.Width, rect.Value.Height, dpi * 100.0);
                _statusBadgeText.Foreground = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225));
            }
        }

        private void TriggerFullscreenTranslate()
        {
            if (_isProcessing || _hwnd == IntPtr.Zero) return;

            PhysicalRect monRect = Win32Helper.GetActiveMonitorRectPx();
            _isStandby = false;
            Win32Helper.MoveWindowPhysical(_hwnd, monRect);
            Show();
            RunTranslateForRect(monRect, 0, 0);
        }

        private void TriggerTranslate()
        {
            if (_isProcessing || _hwnd == IntPtr.Zero)
                return;

            if (_fullscreenMode)
            {
                TriggerFullscreenTranslate();
                return;
            }

            double dpi = GetDpiScale();
            int insetPx = (int)Math.Round(ToolbarHeight * dpi);
            PhysicalRect? rectOpt = Win32Helper.GetCaptureRectPx(_hwnd, insetPx);
            if (!rectOpt.HasValue)
            {
                ShowError("Gagal Menangkap Layar", "Koordinat layar jendela tidak tersedia.", false);
                return;
            }

            RunTranslateForRect(rectOpt.Value, 0, 0);
        }

        private async void RunTranslateForRect(PhysicalRect captureRect, double offsetDipX, double offsetDipY)
        {
            if (_isProcessing || _hwnd == IntPtr.Zero)
                return;

            if (IsActiveApiKeyMissing())
            {
                string provName = _config.provider == "deepl" ? "DeepL" : "Google AI Studio (Gemini)";
                ShowError(
                    "API Key " + provName + " Belum Diisi",
                    "API key " + provName + " masih kosong.\nKlik tombol ⚙ (atau ikon System Tray → Pengaturan) untuk mengisi API key,\natau ganti mesin ke 'Gratis (Tanpa API Key)'.\nFile konfigurasi:\n" + _configPath,
                    true);
                return;
            }

            _lastRenderOffsetX = offsetDipX;
            _lastRenderOffsetY = offsetDipY;

            double dpi = GetDpiScale();
            LangOption srcLang = (_srcCombo.SelectedItem as LangOption) ?? SourceLangs[1];
            LangOption dstLang = (_dstCombo.SelectedItem as LangOption) ?? TargetLangs[0];
            AppConfig cfgSnapshot = new AppConfig
            {
                provider = _config.provider,
                gemini_api_key = _config.gemini_api_key,
                gemini_model = _config.gemini_model,
                deepl_api_key = _config.deepl_api_key,
                source_lang = _config.source_lang,
                target_lang = _config.target_lang,
                show_original_text = _config.show_original_text,
                auto_fallback_on_429 = _config.auto_fallback_on_429
            };
            string cfgPath = _configPath;

            _isProcessing = true;
            _btnTranslate.IsEnabled = false;
            HideAllPanels();
            _statusBadge.Visibility = Visibility.Collapsed;
            _loadingPanel.Visibility = Visibility.Visible;

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                // 1. Tangkap layar + OCR di thread latar belakang (UI tidak membeku)
                OcrOutput ocrOut = await Task.Run(async () =>
                {
                    string capErr;
                    using (Bitmap bmp = Win32Helper.CaptureScreenRegion(captureRect, out capErr))
                    {
                        if (bmp == null)
                            throw new InvalidOperationException(capErr);
                        return await OcrService.RecognizeBitmapAsync(bmp, srcLang.OcrPrefix, srcLang.Display);
                    }
                });

                if (ocrOut.Blocks == null || ocrOut.Blocks.Count == 0 || string.IsNullOrWhiteSpace(ocrOut.Text))
                {
                    sw.Stop();
                    _lastTranslated = "";
                    _lastBlocks.Clear();
                    _lastTranslatedBlocks.Clear();
                    HideAllPanels();
                    _btnClear.Visibility = Visibility.Visible;
                    _btnViewMode.Visibility = Visibility.Collapsed;
                    _resultHeader.Text = "OCR [" + ocrOut.LanguageTag + "] • " + sw.ElapsedMilliseconds + " ms";
                    _resultText.Text = "Tidak ada teks terdeteksi di area kotak.";
                    _originalHeader.Visibility = Visibility.Collapsed;
                    _originalText.Visibility = Visibility.Collapsed;
                    _btnCopy.Visibility = Visibility.Collapsed;
                    _resultPanel.Visibility = Visibility.Visible;
                    return;
                }

                List<string> blockTexts = new List<string>(ocrOut.Blocks.Count);
                foreach (OcrBlock b in ocrOut.Blocks)
                {
                    blockTexts.Add(b.Text);
                }

                // 2. Terjemahkan semua blok dalam 1 permintaan batch (Gemini / Google Gratis / DeepL)
                TranslationOutput tr = await TranslatorService.TranslateBlocksAsync(
                    cfgSnapshot,
                    cfgPath,
                    blockTexts,
                    srcLang.Code,
                    srcLang.Display,
                    dstLang.Code,
                    dstLang.Display,
                    dstLang.DeepLCode);

                sw.Stop();
                _lastTranslated = tr.TranslatedText;
                _lastBlocks = ocrOut.Blocks;
                _lastTranslatedBlocks = tr.TranslatedBlocks ?? new List<string>();
                _lastCaptureDpi = dpi;

                // Jika auto-discovery menemukan model Gemini baru yang berhasil, simpan otomatis ke config.json
                if (cfgSnapshot.provider == "gemini" &&
                    !string.IsNullOrEmpty(tr.EngineLabel) &&
                    !string.Equals(_config.gemini_model, tr.EngineLabel, StringComparison.OrdinalIgnoreCase))
                {
                    _config.gemini_model = tr.EngineLabel;
                    string saveErr;
                    ConfigManager.Save(_config, _configPath, out saveErr);
                }

                HideAllPanels();
                _btnClear.Visibility = Visibility.Visible;
                _btnViewMode.Visibility = Visibility.Visible;
                _btnViewMode.Content = _inPlaceMode ? "Daftar" : "Posisi";

                string srcInfo = !string.IsNullOrEmpty(tr.DetectedSourceLang) ? tr.DetectedSourceLang : ocrOut.LanguageTag;
                string summary = "[" + tr.EngineLabel + "] " + srcInfo + " → " + dstLang.Code + " • " + _lastBlocks.Count + " blok • " + sw.ElapsedMilliseconds + " ms";

                // Siapkan isi panel Daftar (jika pengguna klik tombol 'Daftar')
                _resultHeader.Text = summary;
                _resultText.Text = tr.TranslatedText;
                _btnCopy.Visibility = _clickThrough ? Visibility.Collapsed : Visibility.Visible;

                if (_config.show_original_text)
                {
                    _originalHeader.Visibility = Visibility.Visible;
                    _originalText.Visibility = Visibility.Visible;
                    _originalText.Text = ocrOut.Text;
                }
                else
                {
                    _originalHeader.Visibility = Visibility.Collapsed;
                    _originalText.Visibility = Visibility.Collapsed;
                }

                if (_inPlaceMode)
                {
                    RenderInPlaceBlocks();
                    _inPlaceCanvas.Visibility = Visibility.Visible;
                    _statusBadgeText.Text = summary + " (blok teks lalu Ctrl+C salin | S 2× atau Esc untuk bersih)";
                    _statusBadgeText.Foreground = new SolidColorBrush(WpfColor.FromRgb(125, 211, 252));
                    _statusBadge.Visibility = Visibility.Visible;
                }
                else
                {
                    _resultPanel.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                ShowError("Proses Gagal", ex.Message, ex.Message.Contains("API key"));
            }
            finally
            {
                _isProcessing = false;
                _btnTranslate.IsEnabled = true;
            }
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool createdNew;
            using (System.Threading.Mutex mutex = new System.Threading.Mutex(true, "Local\\LensaTerjemah_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "LensaTerjemah sudah berjalan di System Tray.\nTekan tombol T dua kali (T+T) untuk menerjemahkan layar penuh.",
                        "LensaTerjemah",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                Win32Helper.EnablePerMonitorDpiAwareness();
                Application app = new Application();
                app.Run(new OverlayWindow());
            }
        }
    }
}
