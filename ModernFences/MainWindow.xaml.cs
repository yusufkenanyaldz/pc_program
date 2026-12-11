using System;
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
        private const double HeaderHeight = 48;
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

        public FenceData Data { get { return _data; } }
        public void ReloadItems() { LoadItems(); }

        private bool IsPortal { get { return !string.IsNullOrEmpty(_data.PortalPath); } }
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
                if (_data.AutoHide && _contentVisible && !IsMouseOver && !_dragActive)
                    SetContentVisible(false);
            };
            MouseEnter += (s, e) =>
            {
                _autoHideTimer.Stop();
                if (_data.AutoHide && !_contentVisible) SetContentVisible(true);
            };
            MouseLeave += (s, e) =>
            {
                if (_data.AutoHide && _contentVisible) { _autoHideTimer.Stop(); _autoHideTimer.Start(); }
            };

            // Pencere kaydıkça camın gösterdiği duvar kâğıdı parçası da kaysın.
            LocationChanged += (s, e) => ApplyWallpaper();
            SizeChanged += (s, e) => { ApplyWallpaper(); UpdateListRowWidths(); };
            App.WallpaperRefreshed += OnWallpaperRefreshed;

            Loaded += (s, e) =>
            {
                ApplyAppearance();
                StartPortalWatcher();
                ApplyDesktopPin();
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

            WallLayerNext.Background = MakeWallBrush(img);
            WallLayerNext.Opacity = 0;

            var fade = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(700)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            };
            fade.Completed += (s, e) =>
            {
                try
                {
                    WallLayerNext.BeginAnimation(OpacityProperty, null);
                    WallLayer.Background = WallLayerNext.Background;
                    WallLayerNext.Background = null;
                    WallLayerNext.Opacity = 0;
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
            double k = App.WallScale;
            return new Rect((Left - App.WallLeft) * k, (Top - App.WallTop) * k,
                            Math.Max(1, ActualWidth * k), Math.Max(1, ActualHeight * k));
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
                    (Native.GetTopDesktopWindow() != IntPtr.Zero ? "evet" : "hayır") + "\n" +
                "Masaüstüne sabitleme: " + (_app.Config.PinToDesktop ? "açık" : "kapalı") +
                    " — " + Native.PinDiagnostics;

            MessageBox.Show(this, text, "Modern Fences — Tanılama",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>Pencereyi masaüstünün hemen üstüne geri koyar (App çağırır).</summary>
        private bool _pinned;

        /// <summary>
        /// Çiti masaüstü penceresinin çocuğu yapar ya da serbest bırakır.
        /// Sabitken "Masaüstünü göster" çiti gizleyemez ve çit hiçbir normal
        /// pencerenin önüne çıkamaz; karşılığında pencere masaüstünün bir
        /// parçası olur.
        /// </summary>
        public void ApplyDesktopPin()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                if (_app.Config.PinToDesktop)
                {
                    double l = Left, t = Top;
                    _pinned = Native.PinToDesktop(hwnd);
                    if (_pinned)
                    {
                        // Ebeveyn değişince konum ebeveyne göre yorumlanır;
                        // masaüstü sanal ekranın kökeninde olduğu için aynı
                        // değerler geçerli, yine de yeniden uygulanır.
                        Left = l; Top = t;
                        Native.BringToTopWithinParent(hwnd);
                    }
                }
                else if (_pinned || Native.IsPinnedToDesktop(hwnd))
                {
                    double l = Left, t = Top;
                    Native.UnpinFromDesktop(hwnd);
                    _pinned = false;
                    Left = l; Top = t;
                    Native.PlaceAboveDesktop(hwnd);
                }
            }
            catch (Exception ex) { App.LogError(ex); }
        }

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

        public void NudgeZOrder()
        {
            if (_peek || _pinned) return;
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
            Topmost = on;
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
                BeginAnimation(HeightProperty, null);
                Height = to;
                _animating = false;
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
        private void ApplyWallpaper()
        {
            // Zemin rengi her zaman duruyor: cam kurulamazsa görünen bu.
            RootBorder.Background = new SolidColorBrush(Color.FromRgb(0x10, 0x14, 0x1C));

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
            // Masaüstüne sabitlenmişken z-sırasına karışılmaz: pencere
            // zaten masaüstünün çocuğu, kardeşleri arasında durur.
            if (msg == WM_WINDOWPOSCHANGING && !_peek && !_pinned)
            {
                var wp = (WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(WINDOWPOS));
                // "En alt" yerine "masaüstünün hemen üstü": en altta durunca
                // masaüstüne dönüldüğünde Explorer'ın öne aldığı WorkerW
                // pencerenin önüne geçiyor ve çit kayboluyordu.
                IntPtr desk = Native.GetTopDesktopWindow();
                wp.hwndInsertAfter = desk != IntPtr.Zero ? desk : HWND_BOTTOM;
                wp.flags &= ~SWP_NOZORDER;
                Marshal.StructureToPtr(wp, lParam, false);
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

            string source;
            if (IsPortal)
            {
                if (!Directory.Exists(_data.PortalPath))
                {
                    _itemCount = 0;
                    UpdateHeaderBadges();
                    ShowError("Portal klasörü bulunamadı:\n" + _data.PortalPath);
                    return;
                }
                source = _data.PortalPath;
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

            foreach (var e in entries)
            {
                if (_data.ListView) AddListRow(e);
                else AddCard(e);
            }
            _itemCount = entries.Count;
            UpdateHeaderBadges();
            if (entries.Count == 0) ShowEmpty(); else ClearStates();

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

            var txt = new TextBlock
            {
                Text = Path.GetFileName(path),
                Style = (Style)TryFindResource("FenceItemLabelStyle")
            };

            sp.Children.Add(icon);
            sp.Children.Add(txt);
            card.Child = sp;
            card.ToolTip = Path.GetFileName(path);

            // sürükleyerek yeniden dizme
            card.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _dragStart = e.GetPosition(null);
                _dragCandidate = path;
                _didDrag = false;
            };
            card.PreviewMouseMove += (s, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate != path) return;
                Vector diff = e.GetPosition(null) - _dragStart;
                if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                _didDrag = true;
                try { DragDrop.DoDragDrop(card, new DataObject("MF_ITEM", path), DragDropEffects.Move); }
                catch { }
                _dragCandidate = null;
            };
            card.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent("MF_ITEM")) { e.Effects = DragDropEffects.Move; e.Handled = true; }
            };
            // Hedef kartı vurgula: stil tetikleyicisi yerel değerle ezilmesin diye
            // bırakma/çıkış anında ClearValue ile stile geri verilir.
            card.DragEnter += (s, e) =>
            {
                if (!e.Data.GetDataPresent("MF_ITEM")) return;
                if ((string)e.Data.GetData("MF_ITEM") == path) return;
                card.Background = (Brush)TryFindResource("CardReorderTargetBrush");
                card.BorderBrush = (Brush)TryFindResource("AccentBrush");
            };
            card.DragLeave += (s, e) => ClearCardHighlight(card);
            card.Drop += (s, e) =>
            {
                ClearCardHighlight(card);
                if (e.Data.GetDataPresent("MF_ITEM"))
                {
                    ReorderItems((string)e.Data.GetData("MF_ITEM"), path);
                    e.Handled = true;
                }
            };
            card.MouseLeftButtonUp += (s, e) =>
            {
                if (_didDrag) { _didDrag = false; return; } // sürüklemeydi, açma
                Open(path);
            };

            card.ContextMenu = BuildItemMenu(path, card);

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
                Text = Path.GetFileName(path),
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
                FontSize = 11,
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
                try { DragDrop.DoDragDrop(row, new DataObject("MF_ITEM", path), DragDropEffects.Move); }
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
            menu.Items.Add(MenuItem2("Aç", () => Open(path)));
            menu.Items.Add(MenuItem2("Konumunu Aç", () => Reveal(path)));
            menu.Items.Add(MenuItem2("Yeniden Adlandır", () => RenameItem(path)));
            menu.Items.Add(MenuSeparator());
            if (!IsPortal) // portal canlı klasör görünümüdür; öğe koparılmaz
                menu.Items.Add(MenuItem2("Masaüstüne Çıkar", () => MoveToDesktop(path, card)));
            menu.Items.Add(MenuItemDanger("Diskten Sil", () => DeleteFromDisk(path, card)));
            return menu;
        }

        private static MenuItem MenuItem2(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, e) => action();
            return item;
        }

        private void Open(string path)
        {
            try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("Açılamadı: " + ex.Message); }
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
            IkonPaneli.Children.Remove(card);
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
            // DragLeave iç öğelere geçerken de tetiklenir; gerçekten çıkıldı mı diye bak
            var p = e.GetPosition(this);
            if (p.X >= 0 && p.Y >= 0 && p.X <= ActualWidth && p.Y <= ActualHeight) return;

            ShowDropOverlay(false);
            if (_data.AutoHide && !IsMouseOver)
                SetContentVisible(false);
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(DataFormats.FileDrop);
            if (ok)
            {
                ShowDropOverlay(true);
                if (_data.AutoHide && !_contentVisible) SetContentVisible(true);
            }
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void ShowDropOverlay(bool on)
        {
            if (_dragActive == on) return;      // her DragOver'da storyboard başlatma
            _dragActive = on;
            BeginStoryboardOn(on ? "DropOverlayShowStoryboard" : "DropOverlayHideStoryboard", DropOverlay);
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            ShowDropOverlay(false);
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            // Portal ise gerçek klasöre, değilse gizli depoya taşı
            string store = IsPortal ? _data.PortalPath : _app.StorePathFor(_data);
            if (IsPortal && !Directory.Exists(store)) return;
            foreach (string src in (string[])e.Data.GetData(DataFormats.FileDrop))
            {
                try
                {
                    string name = Path.GetFileName(src.TrimEnd(
                        Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    bool isDir = Directory.Exists(src);
                    string dst = App.Unique(Path.Combine(store, name), isDir);
                    // Farklı diskten gelen öğe için kopyala+sil'e düşer
                    App.MovePath(src, dst, isDir);
                }
                catch (Exception ex)
                {
                    App.LogError(ex);
                    MessageBox.Show(
                        "Taşınamadı. Dosya başka bir programda açık olabilir.\n\n" + ex.Message,
                        "Taşıma Hatası");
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
            try { DragMove(); } catch { }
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

            var autoHideItem = new MenuItem
            {
                Header = "Fare ile Aç/Kapat",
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
                Header = "Kilitle (taşıma/boyut kapalı)",
                IsCheckable = true,
                IsChecked = _data.Locked
            };
            lockItem.Click += (s, ev) => { _data.Locked = lockItem.IsChecked; _app.RequestSave(); };
            menu.Items.Add(lockItem);

            menu.Items.Add(MenuSeparator());
            if (!IsPortal)
                menu.Items.Add(MenuItem2("Klasör Portalı Yap…", MakePortal));
            else
                menu.Items.Add(MenuItem2("Portalı Kaldır (normal çit)", RemovePortal));
            menu.Items.Add(MenuItem2("Otomatik Kurallar…", () => RulesDialog.Show(this, _app)));
            menu.Items.Add(MenuItem2("Öğe Klasörünü Aç", OpenStoreFolder));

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

            // --- Masaüstü sayfası ---
            var pageSub = new MenuItem { Header = "Sayfaya Taşı" };
            for (int i = 0; i < 5; i++)
            {
                int pg = i;
                var it = new MenuItem { Header = "Sayfa " + (pg + 1), IsCheckable = true, IsChecked = _data.Page == pg };
                it.Click += (s, ev) =>
                {
                    _data.Page = pg;
                    _app.SaveConfig();
                    _app.ApplyPageVisibility();
                };
                pageSub.Items.Add(it);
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

            var pinItem = new MenuItem
            {
                Header = "Masaüstüne Sabitle (deneysel)",
                IsCheckable = true,
                IsChecked = _app.Config.PinToDesktop,
                ToolTip = "Çitleri masaüstü penceresinin içine alır: \"Masaüstünü göster\" "
                        + "onları gizleyemez ve hiçbir pencerenin önüne çıkamazlar."
            };
            pinItem.Click += (s, ev) =>
            {
                _app.Config.PinToDesktop = pinItem.IsChecked;
                _app.ApplyDesktopPinAll();
                _app.SaveConfig();
            };
            menu.Items.Add(pinItem);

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
