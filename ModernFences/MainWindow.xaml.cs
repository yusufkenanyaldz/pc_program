using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ModernFences
{
    public partial class MainWindow : Window
    {
        private readonly App _app;
        private readonly FenceData _data;
        private bool _contentVisible = true;
        private bool _peek;
        private System.IO.FileSystemWatcher _portalWatcher;
        // Kartların görünümünü etkileyen ayarların son hâli; değişmedikçe
        // ikonlar diskten yeniden okunmaz (ayar penceresi akıcı kalsın).
        private string _itemsSignature;
        private const double HeaderHeight = 52;
        private const double TabStripHeight = 26;

        // öğe sürükle-bırak (yeniden dizme)
        private Point _dragStart;
        private string _dragCandidate;
        private bool _didDrag;

        // Yükseklik animasyonu sürerken ara değerler ayara yazılmasın
        private bool _animating;
        private HwndSource _hwndSource;
        private bool _glass;
        private int _glassCorner;
        // İlk yerleşimde animasyon yok (pencere açılırken sıçramasın)
        private bool _firstLayout = true;
        // Dosya sürükleme pencerenin üzerindeyken auto-hide devreye girmesin
        private bool _dragActive;
        // Fare çıkınca hemen kapatma: kenar geçişlerinde titremeyi önler
        private DispatcherTimer _autoHideTimer;

        // Durum katmanları
        private bool _emptyState;
        private string _errorText;
        private int _itemCount;

        // Çit içi hızlı filtre
        private string _filterText = "";
        private string _filterType = "all";

        // Manyetik hizalama kılavuzları
        private bool _isDraggingWindow;
        private double? _snapX;
        private double? _snapY;

        // Hızlı dosya önizleme kartı (550 ms hover)
        private DispatcherTimer _previewTimer;
        private string _previewPendingPath;

        // Şeffaflık/animasyon çakışma korumaları
        private static readonly SolidColorBrush _fallbackBg = CreateFrozenFallbackBg();
        private int _wallFadeGen;
        private int _heightAnimGen;
        private int _openContextMenuCount;
        private DispatcherTimer _dragWatchTimer;

        private static SolidColorBrush CreateFrozenFallbackBg()
        {
            var b = new SolidColorBrush(Color.FromRgb(0x10, 0x14, 0x1C));
            b.Freeze();
            return b;
        }

        public FenceData Data { get { return _data; } }
        public void ReloadItems() { LoadItems(); }

        private string _currentPortalDir;
        private bool IsPortal { get { return !string.IsNullOrEmpty(_data.PortalPath); } }
        private string ActivePortalPath
        {
            get
            {
                if (!IsPortal) return "";
                if (string.IsNullOrEmpty(_currentPortalDir) || !Directory.Exists(_currentPortalDir))
                    return _data.PortalPath;
                return _currentPortalDir;
            }
        }
        private bool IsGrouped { get { return !string.IsNullOrEmpty(_data.GroupId); } }

        public void SetBoundsFromData()
        {
            Left = _data.X;
            Top = _data.Y;
            Width = _data.Width;
            if (_contentVisible) Height = _data.Height;
            ClampToScreen();
        }

        // Ekran kurulumu değişince (monitör çıkarılınca, çözünürlük düşünce)
        // çit görünmeyen bir koordinatta kalabiliyordu; görünür alana çek.
        private void ClampToScreen()
        {
            try
            {
                double vl = SystemParameters.VirtualScreenLeft;
                double vt = SystemParameters.VirtualScreenTop;
                double vw = SystemParameters.VirtualScreenWidth;
                double vh = SystemParameters.VirtualScreenHeight;
                if (vw <= 0 || vh <= 0) return;

                if (Width > vw) Width = vw;
                if (Left < vl) Left = vl;
                if (Top < vt) Top = vt;
                if (Left + Width > vl + vw) Left = vl + vw - Width;
                // Başlık çubuğu her zaman erişilebilir kalsın
                if (Top + HeaderHeight > vt + vh) Top = vt + vh - HeaderHeight;
            }
            catch { }
        }

        // Sekme şeridini güncelle (grup üyeleri)
        public void RefreshTabs()
        {
            if (TabStrip == null) return;
            TabStrip.Children.Clear();
            var members = _app.GroupMembers(_data.GroupId);
            if (members.Count <= 1) { TabStrip.Visibility = Visibility.Collapsed; return; }
            TabStrip.Visibility = Visibility.Visible;
            foreach (var m in members)
            {
                string tid = m.Id;
                var b = new Button
                {
                    Content = string.IsNullOrEmpty(m.Title) ? "•" : m.Title,
                    // Renkleri stil belirler; koddan atanırsa yerel değer
                    // tetikleyicileri kalıcı olarak devre dışı bırakır.
                    Style = (Style)FindResource("FenceTabButtonStyle"),
                    Tag = (m.Id == _data.Id) ? "Active" : null
                };
                b.Click += (s, e) => _app.ShowTab(_data.GroupId, tid, Left, Top, Width, _data.Height);
                TabStrip.Children.Add(b);
            }
        }

        public MainWindow(App app, FenceData data)
        {
            InitializeComponent();
            _app = app;
            _data = data;

            Width = data.Width;
            Height = data.Height;
            Left = data.X;
            Top = data.Y;
            BaslikYazi.Text = data.Title;
            ClampToScreen();

            // Fare ile aç/kapat (auto-hide). Kapatma 180 ms gecikmeli:
            // kenardan geçerken pencerenin açılıp kapanması titremeye yol açıyordu.
            _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _autoHideTimer.Tick += (s, e) =>
            {
                _autoHideTimer.Stop();
                if (_data.AutoHide && _contentVisible && !IsMouseOver && !_dragActive && _openContextMenuCount == 0)
                    SetContentVisible(false);
            };
            _dragWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _dragWatchTimer.Tick += (s, e) =>
            {
                if (!_dragActive) { _dragWatchTimer.Stop(); return; }
                bool btnDown = System.Windows.Forms.Control.MouseButtons != System.Windows.Forms.MouseButtons.None;
                bool inside = false;
                if (btnDown && IsVisible && ActualWidth > 0 && ActualHeight > 0)
                {
                    try
                    {
                        var mp = System.Windows.Forms.Control.MousePosition;
                        var tl = PointToScreen(new Point(0, 0));
                        var br = PointToScreen(new Point(ActualWidth, ActualHeight));
                        inside = mp.X >= tl.X && mp.X <= br.X && mp.Y >= tl.Y && mp.Y <= br.Y;
                    }
                    catch { inside = false; }
                }
                if (!btnDown || !inside)
                {
                    ShowDropOverlay(false);
                    if (_data.AutoHide && _contentVisible && !IsMouseOver && _openContextMenuCount == 0)
                    {
                        _autoHideTimer.Stop();
                        _autoHideTimer.Start();
                    }
                }
            };
            MouseEnter += (s, e) =>
            {
                _autoHideTimer.Stop();
                if (_dragActive && System.Windows.Forms.Control.MouseButtons == System.Windows.Forms.MouseButtons.None)
                    ShowDropOverlay(false);
                if (_data.AutoHide && !_contentVisible) SetContentVisible(true);
            };
            MouseLeave += (s, e) =>
            {
                if (_data.AutoHide && _contentVisible && _openContextMenuCount == 0)
                {
                    _autoHideTimer.Stop();
                    _autoHideTimer.Start();
                }
            };

            // Pencere kaydıkça camın gösterdiği duvar kâğıdı parçası da kaysın.
            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
            _previewTimer.Tick += (s, e) =>
            {
                _previewTimer.Stop();
                if (!string.IsNullOrEmpty(_previewPendingPath) && IsMouseOver && !_isDraggingWindow && !_dragActive)
                    ShowHoverPreview(_previewPendingPath);
            };
            Deactivated += (s, e) => HideHoverPreview();

            LocationChanged += (s, e) =>
            {
                ApplyWallpaper();
                if (_isDraggingWindow) _app.UpdateSnapGuides(this, out _snapX, out _snapY);
            };
            SizeChanged += (s, e) => { ApplyWallpaper(); UpdateListRowWidths(); };
            App.WallpaperRefreshed += OnWallpaperRefreshed;

            HookLasso();
            HookKeys();
            HookEmptyAreaMenu();

            Loaded += (s, e) =>
            {
                ApplyAppearance();
                StartPortalWatcher();
            };
            Closed += (s, e) =>
            {
                App.WallpaperRefreshed -= OnWallpaperRefreshed;
                StopPortalWatcher();
            };
        }

        // Duvar kâğıdı değişince zemin sert geçiş yapmasın: yeni görüntü
        // üstteki katmana çizilip yumuşakça görünür kılınır, sonra alta
        // kopyalanır. Windows'un kendi geçişiyle aynı hissi versin diye 700 ms.
        private void OnWallpaperRefreshed()
        {
            var img = App.BlurredWallpaper;
            if (img == null || WallLayer == null || WallLayerNext == null)
            {
                ApplyWallpaper();
                return;
            }

            var current = WallLayer.Background as ImageBrush;
            if (current == null || current.ImageSource == null)
            {
                // Zaten boştu: geçişe gerek yok.
                ApplyWallpaper();
                return;
            }
            if (ReferenceEquals(current.ImageSource, img)) return;

            int gen = ++_wallFadeGen;
            var nextBrush = MakeWallBrush(img);
            WallLayerNext.Background = nextBrush;
            WallLayerNext.Opacity = 0;

            var fade = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(700)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            };
            fade.Completed += (s, e) =>
            {
                if (gen != _wallFadeGen) return;
                try
                {
                    WallLayerNext.BeginAnimation(OpacityProperty, null);
                    WallLayer.Background = nextBrush;
                    WallLayerNext.Background = null;
                    WallLayerNext.Opacity = 0;
                    ApplyWallpaper();
                }
                catch (Exception ex) { App.LogError(ex); }
            };
            WallLayerNext.BeginAnimation(OpacityProperty, fade);
        }

        /// <summary>Pencerenin altına denk gelen bulanık parçayı veren fırça.</summary>
        private ImageBrush MakeWallBrush(ImageSource img)
        {
            var brush = new ImageBrush(img)
            {
                Stretch = Stretch.Fill,
                ViewboxUnits = BrushMappingMode.Absolute,
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                Viewport = new Rect(0, 0, 1, 1)
            };
            brush.Viewbox = WallViewbox();
            return brush;
        }

        private Rect WallViewbox()
        {
            double k = App.WallScale > 0 ? App.WallScale : 1.0;
            double lx = double.IsNaN(Left) ? _data.X : Left;
            double ty = double.IsNaN(Top) ? _data.Y : Top;
            double w = ActualWidth > 1 ? ActualWidth : (double.IsNaN(Width) || Width <= 1 ? _data.Width : Width);
            double h = ActualHeight > 1 ? ActualHeight : (double.IsNaN(Height) || Height <= 1 ? _data.Height : Height);
            return new Rect((lx - App.WallLeft) * k, (ty - App.WallTop) * k,
                            Math.Max(1, w * k), Math.Max(1, h * k));
        }

        // Ekranı göremediğimizde camın neden gelmediğini tek bakışta
        // söyleyebilmek için: tek ekran görüntüsü yeter, log aramaya gerek kalmaz.
        private void ShowDiagnostics()
        {
            string text =
                "Sürüm: " + (System.Reflection.Assembly.GetExecutingAssembly()
                    .GetName().Version ?? new Version()) + "\n" +
                "Windows: " + Environment.OSVersion.Version + "\n\n" +
                "CAM / KÖŞE\n" + Native.GlassDiagnostics + "\n\n" +
                "DUVAR KÂĞIDI\n" + App.WallDiagnostics + "\n\n" +
                "Bulanık zemin hazır mı: " + (App.BlurredWallpaper != null ? "evet" : "HAYIR") + "\n" +
                "Bu pencere: " + (int)Left + "," + (int)Top + "  " +
                    (int)ActualWidth + "x" + (int)ActualHeight + "\n" +
                "Cam tonu (alfa): " + _data.A + "   köşe ayarı: " + _data.Corner +
                    "   çizilen köşe: " + _glassCorner + "\n" +
                "Masaüstü penceresi bulundu: " +
                    (Native.GetTopDesktopWindow() != IntPtr.Zero ? "evet" : "hayır") + "\n\n" +
                "ARKA PLAN YÜKÜ\n" + _app.LoadDiagnostics;

            MessageBox.Show(this, text, "Modern Fences — Tanılama",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>Pencereyi masaüstünün hemen üstüne geri koyar (App çağırır).</summary>
        /// <summary>
        /// "Masaüstünü göster" bütün pencereleri küçültüyor; çitler masaüstü
        /// parçası olduğu için küçülmemeli, yerinde kalmalı.
        /// </summary>
        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            if (WindowState != WindowState.Normal)
            {
                try { WindowState = WindowState.Normal; }
                catch (Exception ex) { App.LogError(ex); }
            }
        }

        /// <summary>
        /// Bekçinin tıkta bir kez yaptığı taramanın sonucunu kullanır: bu
        /// pencere zaten doğru katmandaysa hiç SetWindowPos çağrılmaz.
        /// </summary>
        public void NudgeZOrder(IntPtr target, System.Collections.Generic.List<IntPtr> inSlot)
        {
            if (_peek || _isDraggingWindow || !IsVisible) return;
            if (Mouse.LeftButton == MouseButtonState.Pressed) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                if (inSlot != null && inSlot.Contains(hwnd)) return;
                Native.PlaceAt(hwnd, target);
            }
            catch (Exception ex) { App.LogError(ex); }
        }

        public void NudgeZOrder()
        {
            if (_peek || _isDraggingWindow || !IsVisible) return;
            // Bekçi artık koşulsuz çalıştığı için, taşıma/boyutlandırma
            // sırasında araya girmesin.
            if (Mouse.LeftButton == MouseButtonState.Pressed) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.PlaceAboveDesktop(hwnd);
            }
            catch (Exception ex) { App.LogError(ex); }
        }

        // Peek: geçici olarak öne getir (App çağırır)
        public void Peek(bool on)
        {
            _peek = on;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (on)
            {
                Topmost = true;
            }
            else
            {
                Topmost = false;
                if (hwnd != IntPtr.Zero) Native.PlaceAboveDesktop(hwnd);
            }
            BeginStoryboardOn(on ? "PeekEnterStoryboard" : "PeekExitStoryboard", PeekIndicator);
            if (on)
            {
                if (!_contentVisible) SetContentVisible(true); // gizli/daralmış çiti aç
            }
            else
            {
                bool show = _data.AutoHide ? IsMouseOver : !_data.Collapsed;
                SetContentVisible(show);
            }
        }

        // Renk/şeffaflık/boyut/köşe + içerik durumunu uygula
        public void ApplyAppearance()
        {
            ApplyGlass();   // köşe tercihi değişmiş olabilir
            ApplyWallpaper();

            // Zemin bulanık duvar kâğıdı; bu yalnızca onun üstündeki renk tonu.
            TintLayer.Background = new SolidColorBrush(
                Color.FromArgb((byte)_data.A, (byte)_data.R, (byte)_data.G, (byte)_data.B));
            ApplyAccentColor();
            ApplyFenceIcon();

            // Kenarlık, pencereyi DWM'in kırptığı yarıçapla aynı olmalı.
            // Kullanıcının px değeri doğrudan kullanılırsa dışta köşeli,
            // içte yuvarlak ikinci bir çerçeve görünüyordu.
            // Windows 10'da DWM pencereyi yuvarlamaz; burada yuvarlak bir kenarlık
            // çizmek aynı çift köşe hatasını doğurur, o yüzden köşeli bırakılır.
            RootBorder.CornerRadius = new CornerRadius(_glassCorner);
            Width = _data.Width;

            RefreshTabs();
            if (ItemsSignature() != _itemsSignature) LoadItems();

            bool show;
            if (_data.AutoHide) show = IsMouseOver;      // fare üstündeyse açık
            else show = !_data.Collapsed;                // değilse manuel duruma göre
            SetContentVisible(show);
            _firstLayout = false;
        }

        private double ExpandedHeight
        {
            get { return _data.Height > 60 ? _data.Height : 420; }
        }

        private void SetContentVisible(bool visible)
        {
            _contentVisible = visible;
            double target = visible ? ExpandedHeight : CollapsedHeight;

            // Daralmış hâlde görünmez boyutlandırma tutamakları başlık
            // düğmelerinin (✕ / — / ➕) üstüne binip tıklamayı yiyordu.
            var vis = visible ? Visibility.Visible : Visibility.Collapsed;
            if (ThumbRight != null) ThumbRight.Visibility = vis;
            if (ThumbBottom != null) ThumbBottom.Visibility = vis;
            if (ThumbCorner != null) ThumbCorner.Visibility = vis;

            UpdateHeaderBadges();
            if (PortalBreadcrumbBar != null)
            {
                PortalBreadcrumbBar.Visibility = (visible && IsPortal) ? Visibility.Visible : Visibility.Collapsed;
                if (visible && IsPortal) RebuildPortalBreadcrumb();
            }
            if (FilterBar != null)
                FilterBar.Visibility = (visible && _data.ShowFilter) ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) HideHoverPreview();

            // İlk yerleşimde animasyon yok: pencere açılırken sıçramasın.
            if (_firstLayout || !IsLoaded)
            {
                Icerik.Visibility = vis;
                ApplyStatePanels();
                Height = target;
                return;
            }

            ApplyStatePanels();

            if (visible)
            {
                Icerik.Visibility = Visibility.Visible;
                BeginStoryboardOn("ContentExpandStoryboard", Icerik);
                AnimateHeight(target, 180, null);
            }
            else
            {
                BeginStoryboardOn("ContentCollapseStoryboard", Icerik);
                AnimateHeight(target, 160, () =>
                {
                    if (_contentVisible) return;   // bu arada tekrar açıldıysa dokunma
                    Icerik.Visibility = Visibility.Collapsed;
                });
            }
        }

        // Pencere yüksekliğini tek seferlik, yumuşak bir geçişle değiştirir.
        // FillBehavior.Stop + BeginAnimation(..., null) şart: aksi hâlde animasyon
        // Height üzerinde kalır ve ThumbBottom/ThumbCorner ile boyutlandırma çalışmaz.
        private void AnimateHeight(double to, int ms, Action onDone)
        {
            int gen = ++_heightAnimGen;
            _animating = true;
            var anim = new DoubleAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(ms),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            anim.Completed += (s, e) =>
            {
                if (gen != _heightAnimGen) return;
                BeginAnimation(HeightProperty, null);
                Height = to;
                _animating = false;
                ApplyWallpaper();
                if (onDone != null) onDone();
            };
            BeginAnimation(HeightProperty, anim);
        }

        private void BeginStoryboardOn(string key, FrameworkElement target)
        {
            if (target == null) return;
            try
            {
                var sb = TryFindResource(key) as Storyboard;
                if (sb != null) sb.Begin(target);
            }
            catch (Exception ex) { App.LogError(ex); }
        }

        // Boş / hata katmanları yalnızca içerik açıkken görünür.
        private void ApplyStatePanels()
        {
            if (EmptyStatePanel == null || ErrorStatePanel == null) return;
            bool show = _contentVisible;
            bool err = _errorText != null;
            if (err) ErrorMessageText.Text = _errorText;
            ErrorStatePanel.Visibility = (show && err) ? Visibility.Visible : Visibility.Collapsed;
            EmptyStatePanel.Visibility = (show && !err && _emptyState) ? Visibility.Visible : Visibility.Collapsed;
        }

        // Daralmışken pencere yüksekliği: başlık + (varsa) sekme şeridi.
        // Sabit 40 px, sekmeli kutularda başlığı kırpıyordu.
        private double CollapsedHeight
        {
            get
            {
                double tabs = 0;
                if (TabStrip != null && TabStrip.Visibility == Visibility.Visible)
                {
                    tabs = TabStrip.ActualHeight > 1 ? TabStrip.ActualHeight : TabStripHeight;
                    tabs += TabStrip.Margin.Top + TabStrip.Margin.Bottom;
                }
                double border = (RootBorder == null) ? 2
                    : RootBorder.BorderThickness.Top + RootBorder.BorderThickness.Bottom;
                return HeaderHeight + tabs + border;
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeDesktopWidget(hwnd);       // masaüstüne yapıştır (hep altta)
            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource != null) _hwndSource.AddHook(WndProc);
            ApplyGlass();
        }

        // Camı (ve köşe yuvarlaklığını) uygula. Köşe ayarı değişince yeniden çağrılır.
        private void ApplyGlass()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            bool glass;
            _glassCorner = Native.ApplyGlass(hwnd, _data.Corner, out glass);
            _glass = glass;

            // Pencere opak kalır: cam görüntüsünü bulanık duvar kâğıdını
            // kendimiz çizerek elde ediyoruz, DWM'e bırakmıyoruz.
            if (_hwndSource != null && _hwndSource.CompositionTarget != null)
                _hwndSource.CompositionTarget.BackgroundColor = Colors.Black;
        }

        // Pencerenin zeminine, bulanık duvar kâğıdının tam o konuma denk
        // gelen parçasını koyar. Bitmap dondurulmuş ve paylaşımlı; burada
        // yalnızca Viewbox değişir, bu yüzden taşımada da ucuzdur.
        private void ApplyFenceIcon()
        {
            if (FenceIconBox == null || FenceIconPath == null) return;
            string key = string.IsNullOrWhiteSpace(_data.IconKey) ? "folder" : _data.IconKey;
            var geo = FenceIcons.GetGeometry(key);
            if (geo == null)
            {
                FenceIconBox.Visibility = Visibility.Collapsed;
                BaslikYazi.Margin = new Thickness(14, 0, 8, 0);
                return;
            }
            Color ac = Color.FromRgb(0x38, 0xBD, 0xF8);
            try
            {
                if (!string.IsNullOrWhiteSpace(_data.AccentHex))
                    ac = (Color)ColorConverter.ConvertFromString(_data.AccentHex);
            }
            catch { }
            FenceIconPath.Data = geo;
            FenceIconPath.Stroke = new SolidColorBrush(ac);
            FenceIconBox.Background = new SolidColorBrush(Color.FromArgb(0x26, ac.R, ac.G, ac.B));
            FenceIconBox.BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, ac.R, ac.G, ac.B));
            FenceIconBox.Visibility = Visibility.Visible;
            BaslikYazi.Margin = new Thickness(0, 0, 8, 0);
        }

        private void ApplyWallpaper()
        {
            // Zemin rengi donmuş tek fırça: her piksel hareketinde yeni nesne üretmez.
            if (!ReferenceEquals(RootBorder.Background, _fallbackBg))
                RootBorder.Background = _fallbackBg;

            var img = App.BlurredWallpaper;
            if (WallLayer == null) return;
            if (img == null) { WallLayer.Background = null; return; }

            var brush = WallLayer.Background as ImageBrush;
            if (brush == null || !ReferenceEquals(brush.ImageSource, img))
                WallLayer.Background = MakeWallBrush(img);
            else
                brush.Viewbox = WallViewbox();

            // Geçiş sürerken üstteki katman da pencereyle birlikte kaysın.
            var next = WallLayerNext == null ? null : WallLayerNext.Background as ImageBrush;
            if (next != null) next.Viewbox = WallViewbox();
        }

        // Pencere z-sırasını değiştirmeye çalıştığında onu en ALTA zorla
        // (diğer programların üstüne çıkmasın, masaüstünde kalsın).
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int SPI_SETDESKWALLPAPER = 0x0014;
        private const int SWP_NOZORDER = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x, y, cx, cy;
            public int flags;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_WINDOWPOSCHANGING && !_peek)
            {
                var wp = (WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(WINDOWPOS));
                if (_isDraggingWindow)
                {
                    // Taşıma sırasında Z-sırasına dokunma (kart kaybolmasın).
                    wp.flags |= SWP_NOZORDER;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
                else if ((wp.flags & SWP_NOZORDER) == 0)
                {
                    bool alreadyInSlot;
                    IntPtr insertAfter = Native.GetDesktopInsertAfter(hwnd, out alreadyInSlot);
                    if (alreadyInSlot)
                        wp.flags |= SWP_NOZORDER;
                    else
                        wp.hwndInsertAfter = insertAfter;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
            else if (msg == WM_SETTINGCHANGE && wParam.ToInt64() == SPI_SETDESKWALLPAPER)
            {
                // Duvar kâğıdı değişti: dosya gerçekten yazılana kadar bekle.
                _app.ScheduleWallpaperRebuild();
            }
            return IntPtr.Zero;
        }

        // ------------------------------------------------------------------
        //  ÖĞELER
        // ------------------------------------------------------------------
        private void LoadItems()
        {
            IkonPaneli.Children.Clear();
            ClearStates();
            _lassoActive = false;
            if (LassoRect != null) LassoRect.Visibility = Visibility.Collapsed;

            string source;
            if (IsPortal)
            {
                string targetDir = ActivePortalPath;
                if (!Directory.Exists(targetDir))
                {
                    _itemCount = 0;
                    UpdateHeaderBadges();
                    RebuildPortalBreadcrumb();
                    ShowError("Klasör veya ağ paylaşımı şu an erişilebilir değil:\n" + targetDir);
                    return;
                }
                source = targetDir;
                RebuildPortalBreadcrumb();
            }
            else source = _app.StorePathFor(_data);

            string[] dirs, files;
            try
            {
                dirs = Directory.GetDirectories(source);
                files = Directory.GetFiles(source);
            }
            catch (Exception ex)
            {
                // Erişim izni olmayan bir portal klasörü uygulamayı çökertiyordu
                App.LogError(ex);
                _itemCount = 0;
                UpdateHeaderBadges();
                ShowError("Klasör okunamadı:\n" + ex.Message);
                _itemsSignature = ItemsSignature();
                return;
            }

            Array.Sort(dirs, CompareEntries);
            Array.Sort(files, CompareEntries);

            var entries = new System.Collections.Generic.List<string>();
            entries.AddRange(dirs);
            entries.AddRange(files);
            if (_data.Sort == 2) ApplyManualOrder(entries);

            _itemCount = entries.Count;
            bool filtering = _data.ShowFilter && (!string.IsNullOrEmpty(_filterText) || _filterType != "all");
            int shownCount = 0;
            foreach (var e in entries)
            {
                if (filtering && !MatchesFilter(e)) continue;
                if (_data.ListView) AddListRow(e);
                else AddCard(e);
                shownCount++;
            }
            UpdateHeaderBadges();
            if (shownCount == 0)
            {
                if (EmptyStateText != null)
                    EmptyStateText.Text = filtering
                        ? "Filtreyle eşleşen öğe bulunamadı"
                        : "Program, klasör veya dosyaları buraya sürükleyin";
                ShowEmpty();
            }
            else ClearStates();

            _itemsSignature = ItemsSignature();
        }

        // Elle sıralama kararlı olmalı: listede adı geçmeyen yeni öğeler
        // her yenilemede yer değiştiriyordu; artık alfabetik sıralarını
        // koruyarak sona ekleniyorlar.
        private void ApplyManualOrder(System.Collections.Generic.List<string> entries)
        {
            var original = new System.Collections.Generic.Dictionary<string, int>();
            for (int i = 0; i < entries.Count; i++) original[entries[i]] = i;
            entries.Sort((x, y) =>
            {
                int c = OrderIndex(x).CompareTo(OrderIndex(y));
                return c != 0 ? c : original[x].CompareTo(original[y]);
            });
        }

        private string ItemsSignature()
        {
            string order = (_data.Order == null) ? "" : string.Join(",", _data.Order.ToArray());
            return _data.IconSize + "|" + (_data.IconTint ? 1 : 0) + "|" + _data.IconFade
                 + "|" + _data.Sort + "|" + (_data.ListView ? 1 : 0) + "|" + _data.PortalPath + "|" + order;
        }

        private int OrderIndex(string path)
        {
            int i = _data.Order.IndexOf(Path.GetFileName(path));
            return i < 0 ? int.MaxValue : i;
        }

        private int CompareEntries(string a, string b)
        {
            if (_data.Sort == 1) // türe göre
            {
                int c = string.Compare(Path.GetExtension(a), Path.GetExtension(b),
                    StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
            }
            return string.Compare(Path.GetFileName(a), Path.GetFileName(b),
                StringComparison.OrdinalIgnoreCase);
        }

        // Artık metin kartların arasına eklenmiyor; XAML'deki
        // EmptyStatePanel / ErrorStatePanel katmanları gösteriliyor.
        private void ShowEmpty()
        {
            _emptyState = true;
            _errorText = null;
            ApplyStatePanels();
        }

        private void ShowError(string text)
        {
            _emptyState = false;
            _errorText = text;
            ApplyStatePanels();
        }

        private void ClearStates()
        {
            _emptyState = false;
            _errorText = null;
            ApplyStatePanels();
        }

        // =====================================================================
        //  COKLU SECIM
        //  Tek tiklama ogeyi ACAR (Fences davranisi), bu yuzden secim
        //  Ctrl/Shift tiklama ve bos alanda lasso ile yapilir.
        // =====================================================================
        private readonly HashSet<string> _selected =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _selAnchor;          // Shift ile aralik secimi icin
        private Point _lassoStart;
        private bool _lassoActive;
        private HashSet<string> _lassoBase; // Ctrl ile lasso: onceki secim korunur

        /// <summary>Panelde duran kartlar, ekrandaki sirasiyla.</summary>
        private List<Border> Cards()
        {
            var list = new List<Border>();
            foreach (var ch in IkonPaneli.Children)
            {
                var b = ch as Border;
                if (b != null && b.Tag is string) list.Add(b);
            }
            return list;
        }

        /// <summary>Secili yollar, panel sirasinda (islemler bu sirayi kullanir).</summary>
        public List<string> SelectedPaths()
        {
            var list = new List<string>();
            foreach (var c in Cards())
            {
                string p = (string)c.Tag;
                if (_selected.Contains(p)) list.Add(p);
            }
            return list;
        }

        private void PaintCard(Border card)
        {
            if (card == null) return;
            if (_selected.Contains((string)card.Tag))
            {
                card.Background = (Brush)TryFindResource("CardSelectedBrush");
                card.BorderBrush = (Brush)TryFindResource("CardSelectedBorderBrush");
            }
            else ClearCardHighlight(card);   // yerel degeri kaldir: stil tetikleyicileri geri gelsin
        }

        private void RepaintSelection()
        {
            foreach (var c in Cards()) PaintCard(c);
            UpdateHeaderBadges();
        }

        public void ClearSelection()
        {
            if (_selected.Count == 0) return;
            _selected.Clear();
            _selAnchor = null;
            RepaintSelection();
        }

        private void SelectOnly(string path)
        {
            _selected.Clear();
            if (path != null) _selected.Add(path);
            _selAnchor = path;
            RepaintSelection();
        }

        private void ToggleSelect(string path)
        {
            if (!_selected.Remove(path)) _selected.Add(path);
            _selAnchor = path;
            RepaintSelection();
        }

        private void SelectRangeTo(string path)
        {
            var cards = Cards();
            int to = cards.FindIndex(c => string.Equals((string)c.Tag, path, StringComparison.OrdinalIgnoreCase));
            int from = _selAnchor == null ? to
                : cards.FindIndex(c => string.Equals((string)c.Tag, _selAnchor, StringComparison.OrdinalIgnoreCase));
            if (to < 0) return;
            if (from < 0) from = to;
            if (from > to) { int t = from; from = to; to = t; }
            _selected.Clear();
            for (int i = from; i <= to; i++) _selected.Add((string)cards[i].Tag);
            RepaintSelection();
        }

        private void SelectAllItems()
        {
            _selected.Clear();
            foreach (var c in Cards()) _selected.Add((string)c.Tag);
            RepaintSelection();
        }

        /// <summary>Artik panelde olmayan yollari secimden dusurur.</summary>
        private void PruneSelection()
        {
            var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in Cards()) live.Add((string)c.Tag);
            _selected.RemoveWhere(x => !live.Contains(x));
            if (_selAnchor != null && !live.Contains(_selAnchor)) _selAnchor = null;
        }

        /// <summary>Bir islem hangi ogelere uygulanacak: secimdeyse secimin tamami.</summary>
        private List<string> Targets(string clicked)
        {
            if (clicked != null && _selected.Contains(clicked) && _selected.Count > 1)
                return SelectedPaths();
            return new List<string> { clicked };
        }

        // =====================================================================
        //  LASSO: bos alanda surukleyerek secme
        // =====================================================================
        /// <summary>Cit icinde BOS alana sag tik: yapistir / tumunu sec / yenile.</summary>
        private void HookEmptyAreaMenu()
        {
            IkonPaneli.PreviewMouseRightButtonUp += (s, e) =>
            {
                if (e.OriginalSource != IkonPaneli) return;
                try
                {
                    var menu = CreateGlassMenu();
                    bool pano = false;
                    try { pano = Clipboard.ContainsFileDropList(); } catch { }
                    if (pano)
                    {
                        menu.Items.Add(MenuItem2("Buraya Yapıştır (Ctrl+V)", () => PasteFromClipboard()));
                        menu.Items.Add(MenuSeparator());
                    }
                    if (Cards().Count > 0)
                        menu.Items.Add(MenuItem2("Tümünü Seç (Ctrl+A)", SelectAllItems));
                    if (_selected.Count > 0)
                        menu.Items.Add(MenuItem2("Seçimi Bırak (Esc)", ClearSelection));
                    menu.Items.Add(MenuItem2("Yenile", () => LoadItems()));
                    menu.Items.Add(MenuSeparator());
                    menu.Items.Add(MenuItem2("Öğe Klasörünü Aç", () =>
                    {
                        string klasor = IsPortal ? ActivePortalPath : _app.StorePathFor(_data);
                        try { Process.Start(new ProcessStartInfo { FileName = klasor, UseShellExecute = true }); } catch { }
                    }));
                    menu.PlacementTarget = IkonPaneli;
                    menu.IsOpen = true;
                    e.Handled = true;
                }
                catch (Exception ex) { App.LogError(ex); }
            };
        }

        private void HookLasso()
        {
            IkonPaneli.PreviewMouseLeftButtonDown += (s, e) =>
            {
                // Yalnizca BOS alan: bir kartin uzerindeysek kart kendi isini yapar.
                if (e.OriginalSource != IkonPaneli) return;
                _lassoStart = e.GetPosition(IkonPaneli);
                _lassoBase = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
                    ? new HashSet<string>(_selected, StringComparer.OrdinalIgnoreCase)
                    : null;
                if (_lassoBase == null) ClearSelection();
                _lassoActive = true;
                IkonPaneli.CaptureMouse();
                Icerik.Focus();
            };

            IkonPaneli.PreviewMouseMove += (s, e) =>
            {
                if (!_lassoActive || e.LeftButton != MouseButtonState.Pressed) return;
                var cur = e.GetPosition(IkonPaneli);
                var r = new Rect(_lassoStart, cur);
                if (r.Width < 3 && r.Height < 3) return;

                // Dikdortgeni ciz (LassoLayer, IkonPaneli ile ayni Grid hucresinde;
                // IkonPaneli'nin Margin'i kadar kaydirmak gerekir).
                var m = IkonPaneli.Margin;
                Canvas.SetLeft(LassoRect, r.X + m.Left);
                Canvas.SetTop(LassoRect, r.Y + m.Top);
                LassoRect.Width = r.Width;
                LassoRect.Height = r.Height;
                LassoRect.Visibility = Visibility.Visible;

                // Kesisen kartlari sec
                _selected.Clear();
                if (_lassoBase != null) foreach (var b in _lassoBase) _selected.Add(b);
                foreach (var c in Cards())
                {
                    var tl = c.TranslatePoint(new Point(0, 0), IkonPaneli);
                    var cr = new Rect(tl.X, tl.Y, c.ActualWidth, c.ActualHeight);
                    if (r.IntersectsWith(cr)) _selected.Add((string)c.Tag);
                }
                RepaintSelection();
                e.Handled = true;
            };

            IkonPaneli.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (!_lassoActive) return;
                _lassoActive = false;
                IkonPaneli.ReleaseMouseCapture();
                LassoRect.Visibility = Visibility.Collapsed;
                _selAnchor = null;
            };
        }

        // =====================================================================
        //  CIT ICI KLAVYE KISAYOLLARI
        //  Esc secimi birakir, Ctrl+A tumunu secer, F2 ad degistirir,
        //  Delete geri donusume yollar, Shift+Delete kalici siler,
        //  Ctrl+C/X kopyalar-keser, Ctrl+V yapistirir, Enter acar.
        // =====================================================================
        // =====================================================================
        //  TOPLU ISLEMLER
        // =====================================================================

        /// <summary>Secili ogeleri Geri Donusum Kutusu'na yollar (geri alinabilir).</summary>
        private void RecycleMany(List<string> paths)
        {
            var real = new List<string>();
            foreach (var p in paths)
                if (!Native.IsRecycleBinEntry(p) && (File.Exists(p) || Directory.Exists(p)))
                    real.Add(p);
            if (real.Count == 0) return;

            string soru = real.Count == 1
                ? "'" + Path.GetFileName(real[0]) + "' Geri Donusum Kutusu'na tasinsin mi?"
                : real.Count + " oge Geri Donusum Kutusu'na tasinsin mi?";
            if (MessageBox.Show(this, soru, "Geri Donusum Kutusuna Tasi",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            if (!Native.SendToRecycleBin(real.ToArray()))
                MessageBox.Show(this, "Bazi ogeler tasinamadi.", "Modern Fences",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            ClearSelection();
            LoadItems();
        }

        /// <summary>Secili ogeleri KALICI siler.</summary>
        private void DeleteManyFromDisk(List<string> paths)
        {
            var real = new List<string>();
            foreach (var p in paths)
                if (!Native.IsRecycleBinEntry(p) && (File.Exists(p) || Directory.Exists(p)))
                    real.Add(p);
            if (real.Count == 0) return;

            string soru = real.Count == 1
                ? "'" + Path.GetFileName(real[0]) + "' KALICI olarak silinsin mi?"
                : real.Count + " oge KALICI olarak silinsin mi?";
            if (MessageBox.Show(this, soru + "\n\nBu islem geri alinamaz!",
                    "Diskten Sil", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

            var hata = new List<string>();
            foreach (var p in real)
            {
                try
                {
                    if (Directory.Exists(p)) Directory.Delete(p, true);
                    else if (File.Exists(p)) File.Delete(p);
                }
                catch (Exception ex) { App.LogError(ex); hata.Add(Path.GetFileName(p)); }
            }
            if (hata.Count > 0)
                MessageBox.Show(this, "Silinemedi:\n" + string.Join("\n", hata.ToArray()),
                    "Diskten Sil", MessageBoxButton.OK, MessageBoxImage.Warning);
            ClearSelection();
            LoadItems();
        }

        /// <summary>Panoya kopyalar. cut=true ise Explorer'in "kes" bayragini da koyar,
        /// boylece baska bir klasore Ctrl+V tasima yapar.</summary>
        private void CopyManyToClipboard(List<string> paths, bool cut)
        {
            var real = new List<string>();
            foreach (var p in paths)
                if (!Native.IsRecycleBinEntry(p) && (File.Exists(p) || Directory.Exists(p)))
                    real.Add(p);
            if (real.Count == 0) return;
            try
            {
                var data = new DataObject();
                var sc = new System.Collections.Specialized.StringCollection();
                foreach (var p in real) sc.Add(p);
                data.SetFileDropList(sc);
                // "Preferred DropEffect": 2 = Move (kes), 5 = Copy
                var ms = new System.IO.MemoryStream(
                    BitConverter.GetBytes(cut ? 2 : 5));
                data.SetData("Preferred DropEffect", ms);
                Clipboard.SetDataObject(data, true);
            }
            catch (Exception ex) { App.LogError(ex); }
        }

        /// <summary>Panodaki dosyalari bu cite yapistirir. Kes ile alinmissa tasir.</summary>
        private void PasteFromClipboard()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList()) return;
                var list = Clipboard.GetFileDropList();
                if (list == null || list.Count == 0) return;

                bool move = false;
                try
                {
                    var dobj = Clipboard.GetDataObject();
                    var ms = dobj != null ? dobj.GetData("Preferred DropEffect") as System.IO.MemoryStream : null;
                    if (ms != null && ms.Length >= 4)
                    {
                        var buf = new byte[4];
                        ms.Position = 0;
                        ms.Read(buf, 0, 4);
                        move = (BitConverter.ToInt32(buf, 0) & 2) != 0;
                    }
                }
                catch { }

                string store = IsPortal ? ActivePortalPath : _app.StorePathFor(_data);
                if (string.IsNullOrEmpty(store) || !Directory.Exists(store)) return;

                int ok = 0;
                var hata = new List<string>();
                foreach (string src in list)
                {
                    if (string.IsNullOrEmpty(src)) continue;
                    try
                    {
                        string trimmed = src.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        string parent = Path.GetDirectoryName(trimmed);
                        // Zaten bu citin icindeyse bir sey yapma
                        if (!string.IsNullOrEmpty(parent) &&
                            string.Equals(parent.TrimEnd('\\'), store.TrimEnd('\\'),
                                          StringComparison.OrdinalIgnoreCase))
                            continue;

                        bool isDir = Directory.Exists(src);
                        if (!isDir && !File.Exists(src)) continue;
                        string dst = App.Unique(Path.Combine(store, Path.GetFileName(trimmed)), isDir);
                        if (move) App.MovePath(src, dst, isDir);
                        else App.CopyPath(src, dst, isDir);
                        ok++;
                    }
                    catch (Exception ex) { App.LogError(ex); hata.Add(Path.GetFileName(src)); }
                }

                if (hata.Count > 0)
                    MessageBox.Show(this, "Yapistirilamadi:\n" + string.Join("\n", hata.ToArray()),
                        "Yapistir", MessageBoxButton.OK, MessageBoxImage.Warning);
                if (ok > 0 || hata.Count > 0) LoadItems();
            }
            catch (Exception ex) { App.LogError(ex); }
        }

        private void HookKeys()
        {
            PreviewKeyDown += (s, e) =>
            {
                // Metin kutusunda yaziliyorsa (filtre cubugu, yeniden adlandirma)
                // kisayollari calistirma.
                if (Keyboard.FocusedElement is TextBox) return;

                bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                var sel = SelectedPaths();

                switch (e.Key)
                {
                    case Key.Escape:
                        if (_selected.Count > 0) { ClearSelection(); e.Handled = true; }
                        break;

                    case Key.A:
                        if (ctrl) { SelectAllItems(); e.Handled = true; }
                        break;

                    case Key.F2:
                        if (sel.Count == 1) { RenameItem(sel[0]); e.Handled = true; }
                        else if (sel.Count > 1)
                        {
                            MessageBox.Show(this,
                                "Yeniden adlandirma tek oge icindir. Secili: " + sel.Count,
                                "Modern Fences", MessageBoxButton.OK, MessageBoxImage.Information);
                            e.Handled = true;
                        }
                        break;

                    case Key.Delete:
                        if (sel.Count > 0)
                        {
                            if (shift) DeleteManyFromDisk(sel);
                            else RecycleMany(sel);
                            e.Handled = true;
                        }
                        break;

                    case Key.C:
                        if (ctrl && sel.Count > 0) { CopyManyToClipboard(sel, false); e.Handled = true; }
                        break;

                    case Key.X:
                        if (ctrl && sel.Count > 0) { CopyManyToClipboard(sel, true); e.Handled = true; }
                        break;

                    case Key.V:
                        if (ctrl) { PasteFromClipboard(); e.Handled = true; }
                        break;

                    case Key.Enter:
                        if (sel.Count > 0)
                        {
                            // Kazara 30 pencere acmayalim.
                            if (sel.Count > 10 && MessageBox.Show(this,
                                    sel.Count + " oge acilacak. Devam edilsin mi?",
                                    "Modern Fences", MessageBoxButton.YesNo,
                                    MessageBoxImage.Question) != MessageBoxResult.Yes)
                            { e.Handled = true; break; }
                            foreach (var p in sel) Open(p);
                            e.Handled = true;
                        }
                        break;
                }
            };
        }

        private void AddCard(string path)
        {
            int isz = _data.IconSize < 16 ? 36 : _data.IconSize;
            var card = new Border
            {
                Width = isz + 44,
                Height = isz + 58,
                Style = (Style)TryFindResource("FenceItemCardStyle"),
                Tag = path,
                AllowDrop = true,
                // Basılı tutma animasyonu stilin tetikleyicisinden gelir; dondurulmuş
                // Freezable paylaşılmaması için transform her kart için ayrı kurulur.
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1)
            };

            var sp = new StackPanel();

            var src = Native.GetIconSource(path, isz);
            FrameworkElement icon;
            if (_data.IconTint && src != null)
            {
                // Icon Tint: simgeyi tek renk (beyaz) siluete çevir
                icon = new System.Windows.Shapes.Rectangle
                {
                    Width = isz,
                    Height = isz,
                    Fill = Brushes.White,
                    OpacityMask = new ImageBrush(src) { Stretch = Stretch.Uniform }
                };
            }
            else
            {
                icon = new Image { Width = isz, Height = isz, Source = src };
            }
            icon.Margin = new Thickness(0, 4, 0, 6);
            icon.Opacity = Math.Max(0.1, _data.IconFade / 100.0); // Chameleon: soluklaştır

            string dispName = Native.DisplayItemName(path);
            var txt = new TextBlock
            {
                Text = dispName,
                Style = (Style)TryFindResource("FenceItemLabelStyle")
            };

            sp.Children.Add(icon);
            sp.Children.Add(txt);
            card.Child = sp;
            card.ToolTip = dispName;

            // sürükleyerek yeniden dizme
            card.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _dragStart = e.GetPosition(null);
                _dragCandidate = path;
                _didDrag = false;

                var mod = Keyboard.Modifiers;
                if ((mod & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    ToggleSelect(path);
                    _dragCandidate = null;   // Ctrl+tiklama secer, surukleme baslatmaz
                    e.Handled = true;
                }
                else if ((mod & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    SelectRangeTo(path);
                    _dragCandidate = null;
                    e.Handled = true;
                }
                else if (!_selected.Contains(path))
                {
                    // Secim disinda bir karta basildi: secim o karta daralir.
                    // (Secili bir karta basmak secimi korur ki coklu surukleme calissin.)
                    SelectOnly(path);
                }
            };
            card.PreviewMouseMove += (s, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate != path) return;
                Vector diff = e.GetPosition(null) - _dragStart;
                if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                _didDrag = true;
                var payload = Targets(path);
                try
                {
                    DragDrop.DoDragDrop(card,
                        payload.Count > 1 ? CreateMultiDragData(payload) : CreateItemDragData(path),
                        DragDropEffects.Copy | DragDropEffects.Move);
                }
                catch { }
                _dragCandidate = null;
            };
            bool isBin = Native.IsRecycleBinEntry(path);
            card.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent("MF_ITEM") || (isBin && e.Data.GetDataPresent(DataFormats.FileDrop)))
                {
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                }
            };
            // Hedef kartı vurgula: stil tetikleyicisi yerel değerle ezilmesin diye
            // bırakma/çıkış anında ClearValue ile stile geri verilir.
            card.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent("MF_ITEM"))
                {
                    if ((string)e.Data.GetData("MF_ITEM") == path) return;
                    card.Background = (Brush)TryFindResource("CardReorderTargetBrush");
                    card.BorderBrush = (Brush)TryFindResource("AccentBrush");
                }
                else if (isBin && e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    card.Background = (Brush)TryFindResource("CardReorderTargetBrush");
                    card.BorderBrush = (Brush)TryFindResource("AccentBrush");
                }
            };
            card.DragLeave += (s, e) => ClearCardHighlight(card);
            card.Drop += (s, e) =>
            {
                ClearCardHighlight(card);
                if (isBin && e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    ShowDropOverlay(false);
                    var dropped = (string[])e.Data.GetData(DataFormats.FileDrop);
                    if (Native.SendToRecycleBin(dropped)) LoadItems();
                    e.Handled = true;
                }
                else if (e.Data.GetDataPresent("MF_ITEM"))
                {
                    string dragged = (string)e.Data.GetData("MF_ITEM");
                    if (isBin && !string.Equals(dragged, path, StringComparison.OrdinalIgnoreCase))
                    {
                        if (Native.SendToRecycleBin(dragged)) LoadItems();
                    }
                    else ReorderItems(dragged, path);
                    e.Handled = true;
                }
            };
            card.MouseLeftButtonUp += (s, e) =>
            {
                if (_didDrag) { _didDrag = false; return; } // sürüklemeydi, açma
                if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
                Open(path);
            };

            AttachHoverPreview(card, path);

            // Menu acilista kurulur: icerigi o anki secime gore degisiyor.
            card.PreviewMouseRightButtonUp += (s, e) =>
            {
                // Secim disinda bir karta sag tiklandiysa secim ona daralir
                // (Explorer de boyle yapar).
                if (!_selected.Contains(path)) SelectOnly(path);

                var pos = card.PointToScreen(e.GetPosition(card));
                var hedefler = Targets(path);

                // Shift basiliysa Windows'un genisletilmis menusu ("Farkli Kopyala"...)
                bool genisletilmis = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

                if (_app.Config.NativeMenu && !Native.IsRecycleBinEntry(path) &&
                    ShellMenu.Show(this, hedefler, (int)pos.X, (int)pos.Y, genisletilmis))
                {
                    // Windows menusu bir sey yapmis olabilir (sil, yeniden adlandir,
                    // ayikla...) - listeyi tazele.
                    Dispatcher.BeginInvoke(new Action(() => { PruneSelection(); LoadItems(); }),
                        System.Windows.Threading.DispatcherPriority.Background);
                    e.Handled = true;
                    return;
                }

                var menu = BuildItemMenu(path, card);
                menu.PlacementTarget = card;
                menu.IsOpen = true;
                e.Handled = true;
            };

            IkonPaneli.Children.Add(card);
        }

        private static void ClearCardHighlight(Border card)
        {
            card.ClearValue(Border.BackgroundProperty);
            card.ClearValue(Border.BorderBrushProperty);
        }

        private void UpdateHeaderBadges()
        {
            if (ItemCountBadge == null || ItemCountText == null) return;
            if (_itemCount <= 0)
            {
                ItemCountBadge.Visibility = Visibility.Collapsed;
                return;
            }

            ItemCountBadge.Visibility = Visibility.Visible;
            ItemCountText.Text = _itemCount.ToString();

            bool collapsed = !_contentVisible;
            ItemCountBadge.Background = (Brush)TryFindResource(
                collapsed ? "BadgeCollapsedBackgroundBrush" : "BadgeNormalBackgroundBrush");
            ItemCountBadge.BorderBrush = (Brush)TryFindResource(
                collapsed ? "BadgeCollapsedBorderBrush" : "BadgeNormalBorderBrush");
            ItemCountText.Foreground = (Brush)TryFindResource(
                collapsed ? "AccentTextBrush" : "TextSecondaryBrush");
        }

        private void UpdateListRowWidths()
        {
            if (!_data.ListView || IkonPaneli == null) return;
            double w = Math.Max(140, (ActualWidth > 0 ? ActualWidth : Width) - 30);
            foreach (var child in IkonPaneli.Children)
            {
                var row = child as Border;
                if (row != null) row.Width = w;
            }
        }

        private void AddListRow(string path)
        {
            double rowWidth = Math.Max(140, (ActualWidth > 0 ? ActualWidth : Width) - 30);
            var row = new Border
            {
                Width = rowWidth,
                Style = (Style)TryFindResource("FenceListRowStyle"),
                Tag = path,
                AllowDrop = true
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var src = Native.GetIconSource(path, 20);
            FrameworkElement icon;
            if (_data.IconTint && src != null)
            {
                icon = new System.Windows.Shapes.Rectangle
                {
                    Width = 18,
                    Height = 18,
                    Fill = Brushes.White,
                    OpacityMask = new ImageBrush(src) { Stretch = Stretch.Uniform },
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
            }
            else
            {
                icon = new Image
                {
                    Width = 18,
                    Height = 18,
                    Source = src,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
            }
            icon.Opacity = Math.Max(0.1, _data.IconFade / 100.0);
            Grid.SetColumn(icon, 0);

            var nameTxt = new TextBlock
            {
                Text = Native.DisplayItemName(path),
                Foreground = (Brush)TryFindResource("TextPrimaryBrush") ?? Brushes.White,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4, 0, 8, 0),
                Effect = TryFindResource("TextReadabilityShadow") as System.Windows.Media.Effects.Effect
            };
            Grid.SetColumn(nameTxt, 1);

            var metaTxt = new TextBlock
            {
                Text = FormatFileMeta(path),
                Foreground = (Brush)TryFindResource("TextMutedBrush") ?? Brushes.LightGray,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(metaTxt, 2);

            grid.Children.Add(icon);
            grid.Children.Add(nameTxt);
            grid.Children.Add(metaTxt);
            row.Child = grid;
            row.ToolTip = Path.GetFileName(path);

            row.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _dragStart = e.GetPosition(null);
                _dragCandidate = path;
                _didDrag = false;
            };
            row.PreviewMouseMove += (s, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate != path) return;
                Vector diff = e.GetPosition(null) - _dragStart;
                if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                _didDrag = true;
                try { DragDrop.DoDragDrop(row, CreateItemDragData(path), DragDropEffects.Copy | DragDropEffects.Move); }
                catch { }
                _dragCandidate = null;
            };
            row.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent("MF_ITEM")) { e.Effects = DragDropEffects.Move; e.Handled = true; }
            };
            row.DragEnter += (s, e) =>
            {
                if (!e.Data.GetDataPresent("MF_ITEM")) return;
                if ((string)e.Data.GetData("MF_ITEM") == path) return;
                row.Background = (Brush)TryFindResource("CardReorderTargetBrush");
                row.BorderBrush = (Brush)TryFindResource("AccentBrush");
            };
            row.DragLeave += (s, e) => ClearCardHighlight(row);
            row.Drop += (s, e) =>
            {
                ClearCardHighlight(row);
                if (e.Data.GetDataPresent("MF_ITEM"))
                {
                    ReorderItems((string)e.Data.GetData("MF_ITEM"), path);
                    e.Handled = true;
                }
            };
            row.MouseLeftButtonUp += (s, e) =>
            {
                if (_didDrag) { _didDrag = false; return; }
                Open(path);
            };

            AttachHoverPreview(row, path);
            row.ContextMenu = BuildItemMenu(path, row);
            IkonPaneli.Children.Add(row);
        }

        private static string FormatFileMeta(string path)
        {
            try
            {
                if (Directory.Exists(path)) return "Klasör";
                var fi = new FileInfo(path);
                if (!fi.Exists) return "";
                string size;
                long b = fi.Length;
                if (b < 1024) size = b + " B";
                else if (b < 1024 * 1024) size = (b / 1024.0).ToString("0.#") + " KB";
                else if (b < 1024L * 1024 * 1024) size = (b / (1024.0 * 1024)).ToString("0.#") + " MB";
                else size = (b / (1024.0 * 1024 * 1024)).ToString("0.##") + " GB";
                return size + " · " + fi.LastWriteTime.ToString("dd.MM.yyyy");
            }
            catch { return ""; }
        }

        private ContextMenu CreateGlassMenu()
        {
            var menu = new ContextMenu();
            var st = TryFindResource("FenceContextMenuStyle") as Style;
            if (st != null) menu.Style = st;
            menu.Opened += (s, e) =>
            {
                _openContextMenuCount++;
                _autoHideTimer.Stop();
            };
            menu.Closed += (s, e) =>
            {
                _openContextMenuCount = Math.Max(0, _openContextMenuCount - 1);
                if (_openContextMenuCount == 0 && _data.AutoHide && _contentVisible && !IsMouseOver && !_dragActive)
                {
                    _autoHideTimer.Stop();
                    _autoHideTimer.Start();
                }
            };
            return menu;
        }

        private Separator MenuSeparator()
        {
            var sep = new Separator();
            var st = TryFindResource("FenceMenuSeparatorStyle") as Style;
            if (st != null) sep.Style = st;
            return sep;
        }

        private MenuItem MenuItemDanger(string header, Action action)
        {
            var item = MenuItem2(header, action);
            var st = TryFindResource("FenceMenuItemDangerStyle") as Style;
            if (st != null) item.Style = st;
            return item;
        }

        private ContextMenu BuildItemMenu(string path, Border card)
        {
            var menu = CreateGlassMenu();
            if (Native.IsRecycleBinEntry(path))
            {
                menu.Items.Add(MenuItem2("Aç", () => Open(path)));
                menu.Items.Add(MenuItem2("Geri Dönüşüm Kutusunu Boşalt…", () =>
                {
                    Native.EmptyRecycleBin(new WindowInteropHelper(this).Handle);
                    LoadItems();
                }));
                menu.Items.Add(MenuSeparator());
                menu.Items.Add(MenuItem2("Masaüstüne Geri Çıkar", () => MoveToDesktop(path, card)));
                return menu;
            }
            var cok = Targets(path);
            if (cok.Count > 1)
            {
                // Coklu secim menusu
                menu.Items.Add(MenuItem2(cok.Count + " öğe seçili — Aç", () =>
                {
                    foreach (var q in cok) Open(q);
                }));
                menu.Items.Add(MenuItem2("Kopyala (Ctrl+C)", () => CopyManyToClipboard(cok, false)));
                menu.Items.Add(MenuItem2("Kes (Ctrl+X)", () => CopyManyToClipboard(cok, true)));
                menu.Items.Add(MenuSeparator());
                if (!IsPortal)
                    menu.Items.Add(MenuItem2("Masaüstüne Çıkar", () =>
                    {
                        foreach (var q in cok) MoveToDesktop(q, null);
                        ClearSelection();
                        LoadItems();
                    }));
                menu.Items.Add(MenuItem2("Geri Dönüşüm Kutusuna Taşı (Delete)", () => RecycleMany(cok)));
                menu.Items.Add(MenuItemDanger("Diskten Sil (Shift+Delete)", () => DeleteManyFromDisk(cok)));
                menu.Items.Add(MenuSeparator());
                menu.Items.Add(MenuItem2("Seçimi Bırak (Esc)", ClearSelection));
                return menu;
            }

            menu.Items.Add(MenuItem2("Aç", () => Open(path)));
            menu.Items.Add(MenuItem2("Kopyala (Yapıştırmak İçin)", () => CopyItemToClipboard(path)));
            menu.Items.Add(MenuItem2("Dosya Yolunu Kopyala", () => CopyPathToClipboard(path)));
            menu.Items.Add(MenuItem2("Konumunu Aç", () => Reveal(path)));
            menu.Items.Add(MenuItem2("Yeniden Adlandır", () => RenameItem(path)));
            menu.Items.Add(MenuSeparator());
            if (!IsPortal) // portal canlı klasör görünümüdür; öğe koparılmaz
                menu.Items.Add(MenuItem2("Masaüstüne Çıkar", () => MoveToDesktop(path, card)));
            menu.Items.Add(MenuItemDanger("Diskten Sil", () => DeleteFromDisk(path, card)));
            menu.Items.Add(MenuSeparator());
            if (Clipboard.ContainsFileDropList())
                menu.Items.Add(MenuItem2("Buraya Yapıştır (Ctrl+V)", PasteFromClipboard));
            menu.Items.Add(MenuItem2("Tümünü Seç (Ctrl+A)", SelectAllItems));
            return menu;
        }

        private static MenuItem MenuItem2(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, e) => action();
            return item;
        }

        /// <summary>Birden cok ogeyi surukleme verisi: disariya FileDrop,
        /// kendi icimizde MF_ITEMS (yeniden dizme icin).</summary>
        private static DataObject CreateMultiDragData(List<string> paths)
        {
            var dobj = new DataObject();
            dobj.SetData("MF_ITEM", paths[0]);          // eski yol: ilk oge
            dobj.SetData("MF_ITEMS", paths.ToArray());
            var real = new List<string>();
            foreach (var p in paths)
                if (!Native.IsRecycleBinEntry(p) && (File.Exists(p) || Directory.Exists(p)))
                    real.Add(p);
            if (real.Count > 0) dobj.SetData(DataFormats.FileDrop, real.ToArray());
            return dobj;
        }

        private static DataObject CreateItemDragData(string path)
        {
            var dobj = new DataObject();
            dobj.SetData("MF_ITEM", path);
            if (!Native.IsRecycleBinEntry(path) && (File.Exists(path) || Directory.Exists(path)))
                dobj.SetData(DataFormats.FileDrop, new string[] { path });
            return dobj;
        }

        private static void CopyItemToClipboard(string path)
        {
            try
            {
                var sc = new System.Collections.Specialized.StringCollection();
                sc.Add(path);
                Clipboard.SetFileDropList(sc);
            }
            catch { }
        }

        private static void CopyPathToClipboard(string path)
        {
            try { Clipboard.SetText(path); }
            catch { }
        }

        private void Open(string path)
        {
            if (Native.IsRecycleBinEntry(path))
            {
                try { Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = "shell:RecycleBinFolder", UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show("Geri Dönüşüm Kutusu açılamadı: " + ex.Message); }
                return;
            }
            if (IsPortal && Directory.Exists(path))
            {
                NavigatePortal(path);
                return;
            }
            try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("Açılamadı: " + ex.Message); }
        }

        public void PlayEntranceAnimation()
        {
            if (RootBorder == null || !IsLoaded) return;
            try
            {
                var tt = RootBorder.RenderTransform as TranslateTransform;
                if (tt == null) { tt = new TranslateTransform(); RootBorder.RenderTransform = tt; }
                var op = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(180)))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                op.Completed += (s, e) => { RootBorder.BeginAnimation(OpacityProperty, null); RootBorder.Opacity = 1.0; };
                var slide = new DoubleAnimation(8.0, 0.0, new Duration(TimeSpan.FromMilliseconds(180)))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                slide.Completed += (s, e) => { tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = 0; };
                RootBorder.BeginAnimation(OpacityProperty, op);
                tt.BeginAnimation(TranslateTransform.YProperty, slide);
            }
            catch { }
        }

        public void NavigatePortal(string targetDir)
        {
            if (!IsPortal || string.IsNullOrWhiteSpace(targetDir)) return;
            if (!Directory.Exists(targetDir))
            {
                MessageBox.Show("Klasöre şu an erişilemiyor:\n" + targetDir, "Portal Klasörü");
                return;
            }
            _currentPortalDir = targetDir;
            LoadItems();
            if (Icerik != null)
            {
                try
                {
                    var fade = new DoubleAnimation(0.42, 1.0, new Duration(TimeSpan.FromMilliseconds(140)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    fade.Completed += (s, e) => { Icerik.BeginAnimation(OpacityProperty, null); Icerik.Opacity = 1.0; };
                    Icerik.BeginAnimation(OpacityProperty, fade);
                }
                catch { }
            }
        }

        private void RebuildPortalBreadcrumb()
        {
            if (PortalBreadcrumbPanel == null || PortalBackBtn == null) return;
            PortalBreadcrumbPanel.Children.Clear();
            if (!IsPortal) return;

            string root = (_data.PortalPath ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string cur = (ActivePortalPath ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            bool atRoot = string.Equals(root, cur, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(cur);
            PortalBackBtn.Opacity = atRoot ? 0.35 : 1.0;
            PortalBackBtn.IsEnabled = !atRoot;

            string rootName = string.IsNullOrWhiteSpace(_data.Title) ? Path.GetFileName(root) : _data.Title;
            if (string.IsNullOrWhiteSpace(rootName)) rootName = root;

            AddCrumb(rootName, root, atRoot);
            if (!atRoot && cur.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                string rel = cur.Substring(root.Length).Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.IsNullOrEmpty(rel))
                {
                    var parts = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                    string acc = root;
                    for (int i = 0; i < parts.Length; i++)
                    {
                        acc = Path.Combine(acc, parts[i]);
                        AddCrumbSep();
                        AddCrumb(parts[i], acc, i == parts.Length - 1);
                    }
                }
            }
        }

        private void AddCrumbSep()
        {
            PortalBreadcrumbPanel.Children.Add(new TextBlock
            {
                Text = "›",
                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
                FontSize = 13,
                Margin = new Thickness(5, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        private void AddCrumb(string label, string fullPath, bool isCurrent)
        {
            var tb = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isCurrent
                    ? Brushes.White
                    : new SolidColorBrush(Color.FromArgb(0xDD, 0xE2, 0xE8, 0xF0)),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = isCurrent ? Cursors.Arrow : Cursors.Hand
            };
            if (!isCurrent)
            {
                string dst = fullPath;
                tb.MouseLeftButtonUp += (s, e) => { NavigatePortal(dst); e.Handled = true; };
            }
            PortalBreadcrumbPanel.Children.Add(tb);
        }

        private void PortalBack_Click(object sender, RoutedEventArgs e)
        {
            if (!IsPortal) return;
            string root = (_data.PortalPath ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string cur = (ActivePortalPath ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(root, cur, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                var parent = Directory.GetParent(cur);
                if (parent != null && parent.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    NavigatePortal(parent.FullName);
                else
                    NavigatePortal(root);
            }
            catch { NavigatePortal(root); }
        }

        private void PortalExplorer_Click(object sender, RoutedEventArgs e)
        {
            string dir = ActivePortalPath;
            if (!string.IsNullOrEmpty(dir))
            {
                try { Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true }); }
                catch { }
            }
        }

        private void PortalTrack_Click(object sender, RoutedEventArgs e)
        {
            if (!IsPortal) return;
            string dir = ActivePortalPath;
            if (string.IsNullOrEmpty(dir)) return;
            string leaf = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var parent = Directory.GetParent(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string label = (parent != null && !string.Equals(parent.FullName.TrimEnd('\\'), (_data.PortalPath ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                ? parent.Name + " · " + leaf
                : (string.IsNullOrEmpty(leaf) ? _data.Title : leaf);
            _app.AddTutanakItem(label, _data.Title, dir);
        }

        private void Reveal(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                else
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch (Exception ex) { MessageBox.Show("Konum açılamadı: " + ex.Message); }
        }

        private void RenameItem(string path)
        {
            bool isDir = Directory.Exists(path);
            string current = isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
            string ext = isDir ? "" : Path.GetExtension(path);

            string input = PromptDialog.Show("Yeni ad:", "Yeniden Adlandır", current);
            if (string.IsNullOrWhiteSpace(input) || input == current) return;

            try
            {
                string dst = App.Unique(Path.Combine(Path.GetDirectoryName(path), input.Trim() + ext), isDir);
                if (isDir) Directory.Move(path, dst);
                else File.Move(path, dst);
                LoadItems();
            }
            catch (Exception ex) { MessageBox.Show("Yeniden adlandırılamadı: " + ex.Message); }
        }

        private void MoveToDesktop(string path, Border card)
        {
            if (Native.IsRecycleBinEntry(path))
            {
                try
                {
                    if (Directory.Exists(path)) Directory.Delete(path, true);
                    Native.SetDesktopRecycleBinHidden(false);
                    RemoveCard(card);
                }
                catch (Exception ex) { MessageBox.Show("Geri Dönüşüm Kutusu çıkarılamadı: " + ex.Message); }
                return;
            }
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            bool isDir = Directory.Exists(path);
            try
            {
                string dst = App.Unique(Path.Combine(desktop, Path.GetFileName(path)), isDir);
                // Aynı uzantıya bakan bir otomatik kural varsa dosyayı anında
                // geri çekiyordu; bu yolu kısa süre kurallardan muaf tut.
                _app.SuppressRuleFor(dst);
                App.MovePath(path, dst, isDir);
                RemoveCard(card);
            }
            catch (Exception ex) { MessageBox.Show("Masaüstüne taşınamadı: " + ex.Message); }
        }

        private void OpenStoreFolder()
        {
            try
            {
                string target = IsPortal ? _data.PortalPath : _app.StorePathFor(_data);
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show("Klasör açılamadı: " + ex.Message); }
        }

        private void DeleteFromDisk(string path, Border card)
        {
            if (MessageBox.Show(
                    $"'{Path.GetFileName(path)}' KALICI olarak silinsin mi?\n\nBu işlem geri alınamaz!",
                    "Diskten Sil", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else if (File.Exists(path)) File.Delete(path);
                RemoveCard(card);
            }
            catch (Exception ex) { MessageBox.Show("Silinemedi: " + ex.Message); }
        }

        private void RemoveCard(Border card)
        {
            if (card != null) IkonPaneli.Children.Remove(card);
            int count = 0;
            foreach (var c in IkonPaneli.Children)
                if (c is Border) count++;
            _itemCount = count;
            UpdateHeaderBadges();
            if (count == 0) ShowEmpty();
        }

        private void ReorderItems(string fromPath, string toPath)
        {
            if (string.IsNullOrEmpty(fromPath) || fromPath == toPath) return;
            _data.Sort = 2; // elle
            var names = new System.Collections.Generic.List<string>();
            foreach (var c in IkonPaneli.Children)
            {
                var b = c as Border;
                if (b != null && b.Tag is string) names.Add(Path.GetFileName((string)b.Tag));
            }
            string fromName = Path.GetFileName(fromPath);
            string toName = Path.GetFileName(toPath);
            names.Remove(fromName);
            int idx = names.IndexOf(toName);
            if (idx < 0) idx = names.Count;
            names.Insert(idx, fromName);
            _data.Order = names;
            _app.SaveConfig();
            LoadItems();
        }

        // ------------------------------------------------------------------
        //  SÜRÜKLE-BIRAK
        // ------------------------------------------------------------------
        private void Window_DragEnter(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            ShowDropOverlay(true);
            // Auto-hide açıkken sürükleyince çiti aç ki büyük bir bırakma alanı olsun
            if (_data.AutoHide && !_contentVisible) SetContentVisible(true);
        }

        private void Window_DragLeave(object sender, DragEventArgs e)
        {
            // DragLeave iç öğelere geçerken de tetiklenir; kenarlarda takılmaması için 4px pay bırak
            var p = e.GetPosition(this);
            if (p.X > 4 && p.Y > 4 && p.X < ActualWidth - 4 && p.Y < ActualHeight - 4) return;

            ShowDropOverlay(false);
            if (_data.AutoHide && !IsMouseOver && _openContextMenuCount == 0)
            {
                _autoHideTimer.Stop();
                _autoHideTimer.Start();
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(DataFormats.FileDrop)
                   || (!IsPortal && Native.IsRecycleBinDrop(e.Data));
            if (ok)
            {
                ShowDropOverlay(true);
                if (_data.AutoHide && !_contentVisible) SetContentVisible(true);
                if ((e.AllowedEffects & DragDropEffects.Move) != 0)
                    e.Effects = DragDropEffects.Move;
                else if ((e.AllowedEffects & DragDropEffects.Copy) != 0)
                    e.Effects = DragDropEffects.Copy;
                else if ((e.AllowedEffects & DragDropEffects.Link) != 0)
                    e.Effects = DragDropEffects.Link;
                else
                    e.Effects = DragDropEffects.Move;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void ShowDropOverlay(bool on)
        {
            if (_dragActive == on) return;      // her DragOver'da storyboard başlatma
            _dragActive = on;
            if (on) _dragWatchTimer.Start();
            else _dragWatchTimer.Stop();
            BeginStoryboardOn(on ? "DropOverlayShowStoryboard" : "DropOverlayHideStoryboard", DropOverlay);
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            ShowDropOverlay(false);
            bool hasFiles = e.Data.GetDataPresent(DataFormats.FileDrop);
            bool isBinDrop = !IsPortal && Native.IsRecycleBinDrop(e.Data);
            if (!hasFiles && !isBinDrop) return;
            // Portal ise gerçek klasöre, değilse gizli depoya taşı
            string store = IsPortal ? ActivePortalPath : _app.StorePathFor(_data);
            if (IsPortal && !Directory.Exists(store)) return;

            if (isBinDrop)
            {
                try
                {
                    string binDir = Path.Combine(store, Native.RecycleBinFolderName);
                    if (!Directory.Exists(binDir)) Directory.CreateDirectory(binDir);
                    Native.SetDesktopRecycleBinHidden(true);
                    Native.ClearIconCache();
                }
                catch (Exception ex) { App.LogError(ex); }
            }

            if (hasFiles)
            {
                string[] droppedFiles = (string[])e.Data.GetData(DataFormats.FileDrop);
                bool copyOnly = (e.AllowedEffects & DragDropEffects.Move) == 0
                             && (e.AllowedEffects & DragDropEffects.Copy) != 0;

                if (droppedFiles != null && droppedFiles.Length > 0)
                {
                    bool anyCloud = false;
                    foreach (string s in droppedFiles)
                        if (Native.IsCloudPlaceholder(s)) { anyCloud = true; break; }

                    Action transfer = () =>
                    {
                        foreach (string src in droppedFiles)
                        {
                            bool isCloud = Native.IsCloudPlaceholder(src);
                            try
                            {
                                // Aynı çitin içindeki öğe kendi üzerine bırakıldıysa taşıma yapma
                                string srcParent = Path.GetDirectoryName(src.TrimEnd(
                                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                                if (!string.IsNullOrEmpty(srcParent) &&
                                    string.Equals(srcParent.TrimEnd('\\'), store.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                                    continue;

                                string name = Path.GetFileName(src.TrimEnd(
                                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                                bool isDir = Directory.Exists(src);
                                string dst = App.Unique(Path.Combine(store, name), isDir);
                                if (copyOnly) App.CopyPath(src, dst, isDir);
                                else App.MovePath(src, dst, isDir);
                            }
                            catch (Exception ex)
                            {
                                App.LogError(ex);
                                string msg = isCloud
                                    ? "Bulut dosyası taşınamadı. OneDrive (veya bulut uygulaması) kapalı/duraklatılmış ya da internet bağlantısı kesik olabilir.\n\n" + ex.Message
                                    : "Taşınamadı. Dosya başka bir programda açık olabilir.\n\n" + ex.Message;
                                Dispatcher.BeginInvoke(new Action(() =>
                                    MessageBox.Show(msg, "Taşıma Hatası")));
                            }
                        }
                    };

                    if (anyCloud)
                    {
                        // Bulut dosyaları indirilirken arayüz donmasın diye arka planda yürüt
                        System.Threading.Tasks.Task.Run(() =>
                        {
                            transfer();
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                LoadItems();
                                if (_data.AutoHide && !IsMouseOver) SetContentVisible(false);
                            }));
                        });
                        return;
                    }
                    else
                    {
                        transfer();
                    }
                }
            }
            LoadItems();
            if (_data.AutoHide && !IsMouseOver) SetContentVisible(false);
        }

        // ------------------------------------------------------------------
        //  PENCERE: taşıma / boyutlandırma / aç-kapat / menü
        // ------------------------------------------------------------------
        private void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;

            // Başlık çubuğunda düğme kalmadı: çift tıklama daralt/genişlet
            // düğmesinin yerini tutuyor (kilitliyken de çalışır).
            if (e.ClickCount == 2)
            {
                ToggleCollapse();
                e.Handled = true;
                return;
            }

            if (_data.Locked) return;
            HideHoverPreview();
            _isDraggingWindow = true;
            _snapX = null;
            _snapY = null;
            try { DragMove(); } catch { }
            finally
            {
                _isDraggingWindow = false;
                _app.HideSnapGuides();
                if (_snapX.HasValue) Left = _snapX.Value;
                if (_snapY.HasValue) Top = _snapY.Value;
                _snapX = null;
                _snapY = null;
                ClampToScreen();
                UpdateBounds();
                ApplyWallpaper();
                NudgeZOrder();
            }
        }

        // Başlığa sağ tık: tüm menü. Düğmeler fareyle görünür.
        private void Header_RightClick(object sender, MouseButtonEventArgs e)
        {
            Menu_Click(HeaderBar, null);
            e.Handled = true;
        }

        private void ResizeRight_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (_data.Locked) return;
            Width = Math.Max(MinWidth, Width + e.HorizontalChange);
        }

        private void ResizeBottom_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (_data.Locked || !_contentVisible) return;
            Height = Math.Max(90, Height + e.VerticalChange);
        }

        private void ResizeCorner_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (_data.Locked) return;
            Width = Math.Max(MinWidth, Width + e.HorizontalChange);
            if (_contentVisible)
                Height = Math.Max(90, Height + e.VerticalChange);
        }

        private void ToggleCollapse()
        {
            if (_data.AutoHide) _data.AutoHide = false; // manuel kontrol -> auto-hide kapansın
            _data.Collapsed = !_data.Collapsed;
            SetContentVisible(!_data.Collapsed);
            _app.RequestSave();
        }

        private void Kapat_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(
                    "Bu pencere kaldırılsın mı?\n\nİçindeki öğeler masaüstüne geri taşınacak.",
                    "Pencereyi Kaldır", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            _app.RemoveFence(this, _data);
        }

        private void Menu_Click(object sender, RoutedEventArgs e)
        {
            var menu = CreateGlassMenu();
            menu.Items.Add(MenuItem2("Çitlerde Ara… (Ctrl+Alt+Space)", () => _app.ShowQuickSearch()));
            menu.Items.Add(MenuItem2("Ayarlar… (renk, şeffaflık, boyut)", OpenSettings));
            menu.Items.Add(MenuItem2("Pencere Adını Değiştir", RenameFence));

            var iconMenu = new MenuItem { Header = "Çit Simgesi" };
            string curIcon = string.IsNullOrWhiteSpace(_data.IconKey) ? "folder" : _data.IconKey;
            var iconMenuStroke = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            for (int ii = 0; ii < FenceIcons.All.Length; ii++)
            {
                var def = FenceIcons.All[ii];
                var mi = new MenuItem
                {
                    Header = def.Label,
                    IsCheckable = true,
                    IsChecked = string.Equals(curIcon, def.Key, StringComparison.OrdinalIgnoreCase),
                    Icon = FenceIcons.CreateIconElement(def.Key, iconMenuStroke, 14)
                };
                mi.Click += (s, ev) =>
                {
                    _data.IconKey = def.Key;
                    ApplyFenceIcon();
                    _app.RequestSave();
                };
                iconMenu.Items.Add(mi);
            }
            menu.Items.Add(iconMenu);
            menu.Items.Add(MenuItem2("Yeni Pencere", () => _app.NewFence()));
            menu.Items.Add(MenuItem2(_contentVisible ? "Daralt" : "Genişlet", ToggleCollapse));

            var listViewItem = new MenuItem
            {
                Header = "Kompakt Liste Görünümü",
                IsCheckable = true,
                IsChecked = _data.ListView
            };
            listViewItem.Click += (s, ev) =>
            {
                _data.ListView = listViewItem.IsChecked;
                LoadItems();
                _app.RequestSave();
            };
            menu.Items.Add(listViewItem);

            var filterItem = new MenuItem
            {
                Header = "Hızlı Filtre Çubuğu",
                IsCheckable = true,
                IsChecked = _data.ShowFilter
            };
            filterItem.Click += (s, ev) =>
            {
                _data.ShowFilter = filterItem.IsChecked;
                if (!_data.ShowFilter)
                {
                    _filterText = "";
                    _filterType = "all";
                    if (FilterBox != null) FilterBox.Text = "";
                    if (ChipAll != null) ChipAll.IsChecked = true;
                }
                if (FilterBar != null)
                    FilterBar.Visibility = (_contentVisible && _data.ShowFilter) ? Visibility.Visible : Visibility.Collapsed;
                LoadItems();
                _app.RequestSave();
            };
            menu.Items.Add(filterItem);

            var hudItem = new MenuItem
            {
                Header = "Alt Çubuğu Göster",
                IsCheckable = true,
                IsChecked = _app.Config.ShowPageHud
            };
            hudItem.Click += (s, ev) => _app.SetPageHudVisible(hudItem.IsChecked);
            menu.Items.Add(hudItem);

            var autoHideItem = new MenuItem
            {
                Header = "Üzerine Gelince Aç",
                IsCheckable = true,
                IsChecked = _data.AutoHide
            };
            autoHideItem.Click += (s, ev) =>
            {
                _data.AutoHide = autoHideItem.IsChecked;
                if (!_data.AutoHide) _data.Collapsed = false;
                ApplyAppearance();
                _app.RequestSave();
            };
            menu.Items.Add(autoHideItem);

            var lockItem = new MenuItem
            {
                Header = "Çiti Kilitle",
                IsCheckable = true,
                IsChecked = _data.Locked
            };
            lockItem.Click += (s, ev) => { _data.Locked = lockItem.IsChecked; _app.RequestSave(); };
            menu.Items.Add(lockItem);

            menu.Items.Add(MenuSeparator());
            if (!IsPortal)
                menu.Items.Add(MenuItem2("Klasör Bağla (Canlı Göster)…", MakePortal));
            else
                menu.Items.Add(MenuItem2("Klasör Bağlantısını Kaldır", RemovePortal));
            menu.Items.Add(MenuItem2("Ağ Paylaşımı Bağla…", () => _app.NewNetworkPortalFence()));
            menu.Items.Add(MenuItem2("Tutanak Takip…", () => TutanakDialog.Show(_app)));
            menu.Items.Add(MenuItem2("Otomatik Kurallar…", () => RulesDialog.Show(this, _app)));
            menu.Items.Add(MenuItem2("Dosyaların Klasörünü Aç", OpenStoreFolder));

            // --- Sekmeler ---
            menu.Items.Add(MenuSeparator());
            menu.Items.Add(MenuItem2("Yeni Sekme", () => _app.AddTab(_data, Left, Top, Width, _data.Height)));
            if (IsGrouped)
            {
                var tabsSub = new MenuItem { Header = "Sekmeye Geç" };
                foreach (var m in _app.GroupMembers(_data.GroupId))
                {
                    string tid = m.Id;
                    tabsSub.Items.Add(MenuItem2(m.Title,
                        () => _app.ShowTab(_data.GroupId, tid, Left, Top, Width, _data.Height)));
                }
                menu.Items.Add(tabsSub);
                menu.Items.Add(MenuItem2("Sekmeyi Ayır", () =>
                {
                    // Gruptan ayrılınca kalan sekmeler gizli kalmasın
                    _app.DetachTab(_data);
                    RefreshTabs();
                }));
            }

            // --- Masaüstü sayfası (dinamik) ---
            _app.Config.EnsurePages();
            var pageSub = new MenuItem { Header = "Sayfaya Taşı" };
            for (int i = 0; i < _app.Config.PageCount; i++)
            {
                int pg = i;
                var it = new MenuItem { Header = _app.Config.GetPageLabel(pg), IsCheckable = true, IsChecked = _data.Page == pg };
                it.Click += (s, ev) =>
                {
                    _data.Page = pg;
                    _app.SaveConfig();
                    _app.ApplyPageVisibility();
                };
                pageSub.Items.Add(it);
            }
            if (_app.Config.PageCount < 12)
            {
                pageSub.Items.Add(MenuSeparator());
                pageSub.Items.Add(MenuItem2("+ Yeni Sayfaya Taşı", () =>
                {
                    int newPg = _app.AddPage(null);
                    _data.Page = newPg;
                    _app.SaveConfig();
                    _app.ApplyPageVisibility();
                }));
            }
            menu.Items.Add(pageSub);

            var startItem = new MenuItem
            {
                Header = "Windows ile Başlat",
                IsCheckable = true,
                IsChecked = _app.Config.StartWithWindows
            };
            startItem.Click += (s, ev) =>
            {
                _app.Config.StartWithWindows = startItem.IsChecked;
                _app.SetStartup(startItem.IsChecked);
                _app.SaveConfig();
            };
            menu.Items.Add(startItem);

            menu.Items.Add(MenuItem2("Tanılama…", ShowDiagnostics));
            menu.Items.Add(MenuSeparator());
            menu.Items.Add(MenuItemDanger("Pencereyi Kaldır", () => Kapat_Click(null, null)));
            // Düzen kaybolmasın: bekleyen kaydı yazdıktan sonra kapat
            menu.Items.Add(MenuItemDanger("Uygulamadan Çık", () => _app.ExitApp()));
            menu.PlacementTarget = (UIElement)sender;
            menu.IsOpen = true;
        }

        private void RenameFence()
        {
            string input = PromptDialog.Show("Pencere başlığı:", "Yeniden Adlandır", _data.Title);
            if (string.IsNullOrWhiteSpace(input)) return;
            _data.Title = input.Trim();
            BaslikYazi.Text = _data.Title;
            _app.RequestSave();
        }

        private void OpenSettings()
        {
            SettingsDialog.Show(this, _data, () =>
            {
                ApplyAppearance();
                _app.RequestSave();
            });
        }

        // ------------------------------------------------------------------
        //  FOLDER PORTAL
        // ------------------------------------------------------------------
        private void MakePortal()
        {
            // Önce gerçek "Klasör Seç" penceresi; olmazsa yol yapıştırma
            string path = Native.PickFolder("Yansıtılacak klasörü seç");
            if (string.IsNullOrEmpty(path))
            {
                string start = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                path = PromptDialog.Show(
                    "Yansıtılacak klasörün tam yolu:\n(Explorer adres çubuğundan kopyalayabilirsin)",
                    "Klasör Portalı", start);
            }
            if (string.IsNullOrWhiteSpace(path)) return;
            path = path.Trim().Trim('"');
            if (!Directory.Exists(path))
            {
                MessageBox.Show("Klasör bulunamadı:\n" + path);
                return;
            }
            _data.PortalPath = path;
            string folderName = Path.GetFileName(path.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            _data.Title = string.IsNullOrEmpty(folderName) ? path : folderName;
            BaslikYazi.Text = _data.Title;
            _app.SaveConfig();
            StartPortalWatcher();
            LoadItems();
        }

        private void RemovePortal()
        {
            _data.PortalPath = "";
            StopPortalWatcher();
            _app.SaveConfig();
            LoadItems();
        }

        private void StartPortalWatcher()
        {
            StopPortalWatcher();
            if (!IsPortal || !Directory.Exists(_data.PortalPath)) return;
            try
            {
                _portalWatcher = new System.IO.FileSystemWatcher(_data.PortalPath)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = System.IO.NotifyFilters.FileName | System.IO.NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                System.IO.FileSystemEventHandler h =
                    (s, e) => Dispatcher.BeginInvoke(new Action(LoadItems));
                _portalWatcher.Created += h;
                _portalWatcher.Deleted += h;
                _portalWatcher.Renamed += (s, e) => Dispatcher.BeginInvoke(new Action(LoadItems));
            }
            catch { }
        }

        private void StopPortalWatcher()
        {
            try
            {
                if (_portalWatcher != null)
                {
                    _portalWatcher.Dispose();
                    _portalWatcher = null;
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------
        //  KONUM/BOYUT KAYDI
        // ------------------------------------------------------------------
        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            UpdateBounds();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            UpdateBounds();
        }

        // ------------------------------------------------------------------
        //  ÖZEL ÜST VURGU RENGİ + ÇİT İÇİ FİLTRE + HIZLI ÖNİZLEME
        // ------------------------------------------------------------------
        private void ApplyAccentColor()
        {
            Color accent = Color.FromRgb(0x38, 0xBD, 0xF8);
            try
            {
                if (!string.IsNullOrWhiteSpace(_data.AccentHex))
                    accent = (Color)ColorConverter.ConvertFromString(_data.AccentHex);
            }
            catch { }

            if (TopEdgeGlowBorder != null)
            {
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, accent.R, accent.G, accent.B), 0.25));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0xBF, accent.R, accent.G, accent.B), 0.5));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, accent.R, accent.G, accent.B), 0.75));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 1.0));
                TopEdgeGlowBorder.Background = g;
            }
            if (PeekTopEdgeBorder != null)
            {
                var pg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
                pg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 0.0));
                pg.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, accent.R, accent.G, accent.B), 0.25));
                pg.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, accent.R, accent.G, accent.B), 0.5));
                pg.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, accent.R, accent.G, accent.B), 0.75));
                pg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 1.0));
                PeekTopEdgeBorder.Background = pg;
            }
            if (PeekIndicator != null)
                PeekIndicator.BorderBrush = new SolidColorBrush(Color.FromArgb(0xB3, accent.R, accent.G, accent.B));
        }

        private bool MatchesFilter(string path)
        {
            string name = Path.GetFileName(path) ?? "";
            if (!string.IsNullOrEmpty(_filterText) &&
                name.IndexOf(_filterText, StringComparison.OrdinalIgnoreCase) < 0)
                return false;

            if (_filterType == "all") return true;
            bool isDir = Directory.Exists(path);
            if (_filterType == "folder") return isDir;
            if (isDir) return false;

            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (_filterType == "img")
                return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif" || ext == ".webp" || ext == ".svg" || ext == ".ico";
            if (_filterType == "doc")
                return ext == ".pdf" || ext == ".doc" || ext == ".docx" || ext == ".xls" || ext == ".xlsx" || ext == ".ppt" || ext == ".pptx" || ext == ".txt" || ext == ".md" || ext == ".csv";
            return true;
        }

        private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _filterText = (FilterBox.Text ?? "").Trim();
            if (FilterPlaceholder != null)
                FilterPlaceholder.Visibility = _filterText.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (FilterClearBtn != null)
                FilterClearBtn.Visibility = _filterText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            LoadItems();
        }

        private void FilterClear_Click(object sender, RoutedEventArgs e)
        {
            if (FilterBox != null) FilterBox.Text = "";
        }

        private void FilterChip_Click(object sender, RoutedEventArgs e)
        {
            var rb = sender as RadioButton;
            _filterType = (rb != null && rb.Tag is string) ? (string)rb.Tag : "all";
            LoadItems();
        }

        private void AttachHoverPreview(FrameworkElement el, string path)
        {
            el.MouseEnter += (s, e) =>
            {
                if (_isDraggingWindow || _dragActive) return;
                _previewPendingPath = path;
                _previewTimer.Stop();
                _previewTimer.Start();
            };
            el.MouseLeave += (s, e) => HideHoverPreview();
            el.PreviewMouseLeftButtonDown += (s, e) => HideHoverPreview();
        }

        private void HideHoverPreview()
        {
            _previewPendingPath = null;
            if (_previewTimer != null) _previewTimer.Stop();
            if (HoverPreviewPopup != null && HoverPreviewPopup.IsOpen)
                HoverPreviewPopup.IsOpen = false;
            if (PreviewThumbImage != null) PreviewThumbImage.Source = null;
        }

        private void ShowHoverPreview(string path)
        {
            if (HoverPreviewPopup == null || string.IsNullOrEmpty(path)) return;
            try
            {
                bool isDir = Directory.Exists(path);
                if (!isDir && !File.Exists(path)) return;

                PreviewNameText.Text = Path.GetFileName(path);
                PreviewPathText.Text = Path.GetDirectoryName(path) ?? "";
                PreviewThumbBorder.Visibility = Visibility.Collapsed;
                PreviewThumbImage.Source = null;

                if (isDir)
                {
                    int cnt = 0;
                    try { cnt = Directory.GetFileSystemEntries(path).Length; } catch { }
                    PreviewMetaText.Text = "Klasör · " + cnt + " öğe";
                }
                else
                {
                    string meta = FormatFileMeta(path);
                    string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
                    if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif")
                    {
                        try
                        {
                            var bmp = new System.Windows.Media.Imaging.BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                            bmp.DecodePixelWidth = 220;
                            bmp.UriSource = new Uri(path, UriKind.Absolute);
                            bmp.EndInit();
                            bmp.Freeze();
                            PreviewThumbImage.Source = bmp;
                            PreviewThumbBorder.Visibility = Visibility.Visible;
                        }
                        catch { }
                    }
                    PreviewMetaText.Text = string.IsNullOrEmpty(meta) ? ext.TrimStart('.').ToUpperInvariant() : meta;
                }

                HoverPreviewPopup.IsOpen = false;
                HoverPreviewPopup.IsOpen = true;
            }
            catch { }
        }

        private void UpdateBounds()
        {
            if (_data == null) return;
            if (_animating) return;   // aç/kapat animasyonunun ara değerleri kaydedilmesin
            if (!double.IsNaN(Left)) _data.X = (int)Left;
            if (!double.IsNaN(Top)) _data.Y = (int)Top;
            _data.Width = (int)Width;
            if (_contentVisible) _data.Height = (int)Height; // sadece açıkken sakla
            _app?.RequestSave();
        }
    }
}
