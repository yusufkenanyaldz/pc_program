using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ModernFences
{
    // =====================================================================
    //  VERİ MODELİ
    // =====================================================================
    public class FenceData
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Title = "ARAÇLAR";
        public int X = 200;
        public int Y = 120;
        public int Width = 300;
        public int Height = 420;
        public bool Collapsed = false;

        // Görünüm: arka plan tonu (ARGB). Varsayılan #33000000 (koyu, yarı şeffaf)
        public int A = 51;
        public int R = 0;
        public int G = 0;
        public int B = 0;

        // Fare üzerine gelince aç, çekilince kapat
        public bool AutoHide = false;

        // Ekstra görünüm
        public int IconSize = 36;   // simge boyutu (px)
        public int Corner = 10;     // köşe yuvarlaklığı
        public bool Locked = false; // taşıma/boyutlandırma kilidi
        public int Sort = 0;        // 0=ada göre, 1=türe göre

        // Folder Portal: doluysa bu çit gerçek bir klasörü canlı yansıtır
        public string PortalPath = "";

        // Elle sıralama (Sort==2) için öğe adlarının sırası
        public List<string> Order = new List<string>();

        // Masaüstü sayfası (0..N)
        public int Page = 0;
        // Sekme grubu (aynı GroupId olanlar tek kutuda sekme). "" = bağımsız
        public string GroupId = "";
        // Icon Tint / Chameleon
        public bool IconTint = false;  // simgeleri tek renk (beyaz) yap
        public int IconFade = 100;     // simge opaklığı 0..100 (Chameleon)
        public bool ListView = false;  // kompakt liste görünümü
    }

    public class RuleData
    {
        public string Ext = "";       // örn ".png" (boşsa uzantıya bakma)
        public string TargetId = "";  // hedef çit Id
        public string Pattern = "";   // ad kalıbı örn "ekran*" (boşsa ada bakma)
    }

    public class AppConfig
    {
        public List<FenceData> Fences = new List<FenceData>();
        public List<RuleData> Rules = new List<RuleData>();
        public bool StartWithWindows = false;
        public int CurrentPage = 0;        // aktif masaüstü sayfası
        public bool DoubleClickHide = false; // masaüstüne çift tıkla gizle
        public bool PinToDesktop = false;    // çitleri masaüstü penceresinin içine al
    }

    // =====================================================================
    //  UYGULAMA (tüm pencereleri yönetir)
    // =====================================================================
    public partial class App : Application
    {
        public static readonly string BaseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ModernFences");
        public static readonly string StoreDir = Path.Combine(BaseDir, "Depo");
        private static readonly string ConfigPath = Path.Combine(BaseDir, "config.txt");
        private static readonly string BackupPath = Path.Combine(BaseDir, "config.bak");
        public static readonly string LogPath = Path.Combine(BaseDir, "hata.log");

        public AppConfig Config { get; private set; }
        private readonly List<MainWindow> _windows = new List<MainWindow>();
        private DispatcherTimer _saveTimer;
        private DispatcherTimer _peekTimer;
        private DispatcherTimer _zWatch;
        private bool _allHidden;
        private Forms.NotifyIcon _tray;

        // Config listeleri UI ve izleyici (watcher) iş parçacığı arasında paylaşılır
        private readonly object _cfgLock = new object();
        // config.txt okunamadıysa açılışta üzerine YAZMA (kullanıcının düzeni kaybolmasın)
        private bool _configLoadFailed;
        // Tek örnek (single instance) kilidi
        private static Mutex _instanceMutex;
        // Üst üste hata penceresi açılmasını önle
        private int _errorPopups;
        // Uygulamanın masaüstüne kendi koyduğu dosyalar kurallardan muaf tutulur
        private readonly Dictionary<string, DateTime> _ruleSkip =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // --- Tek örnek: ikinci kopya config.txt'yi ezmesin ---
            bool isFirst = true;
            try { _instanceMutex = new Mutex(true, @"Local\ModernFences.SingleInstance", out isFirst); }
            catch { isFirst = true; }
            if (!isFirst)
            {
                MessageBox.Show(
                    "Modern Fences zaten çalışıyor.\n\nSimgesi, saatin yanındaki bildirim alanında.",
                    "Modern Fences", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            // --- Beklenmeyen hatalar: kaydet, uygulamayı ayakta tut ---
            DispatcherUnhandledException += OnDispatcherError;
            AppDomain.CurrentDomain.UnhandledException +=
                (s, ev) => LogError(ev.ExceptionObject as Exception);

            Directory.CreateDirectory(BaseDir);
            Directory.CreateDirectory(StoreDir);

            Config = LoadConfig();
            if (Config.Fences.Count == 0)
                Config.Fences.Add(new FenceData());

            foreach (var d in Config.Fences.ToArray())
                OpenFence(d);

            // Ayar dosyası okunamadıysa üzerine yazma; kullanıcı düzeltebilsin.
            // Metin gölgesi hiç değişmiyor: dondurulunca WPF onu paylaşabilir
            // ve her etiket için yeniden işlemez.
            try
            {
                var shadow = TryFindResource("TextReadabilityShadow") as Freezable;
                if (shadow != null && shadow.CanFreeze && !shadow.IsFrozen) shadow.Freeze();
            }
            catch (Exception ex) { LogError(ex); }

            BuildWallpaper();
            StartWallpaperWatch();
            SystemEvents.UserPreferenceChanged += (s, ev) =>
            {
                if (ev.Category == UserPreferenceCategory.Desktop ||
                    ev.Category == UserPreferenceCategory.General)
                    Dispatcher.BeginInvoke(new Action(ScheduleWallpaperRebuild));
            };
            // Çözünürlük değişince boyut değişir: beklemeden yeniden kur.
            SystemEvents.DisplaySettingsChanged += (s, ev) =>
                Dispatcher.BeginInvoke(new Action(BuildWallpaper),
                    System.Windows.Threading.DispatcherPriority.Background);

            // Masaüstüne dönüldüğünde Explorer WorkerW'yi öne alıyor ve
            // çitler onun arkasında kalıyordu. Masaüstü öne geldiğinde
            // pencereleri masaüstünün hemen üstüne geri koy.
            _zWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            // Koşulsuz: "Masaüstünü göster" köşesine tıklandığında ön plan
            // penceresi masaüstü OLMUYOR (görev çubuğu oluyor), bu yüzden
            // eski "yalnızca masaüstü öndeyse" koşulu çitleri kayıp bırakıyordu.
            _zWatch.Tick += (s, ev) =>
            {
                foreach (var w in _windows) w.NudgeZOrder();
            };
            _zWatch.Start();

            if (!_configLoadFailed) SaveConfig();

            // Cam/köşe sonucu tanılama için loga yazılır: ekranı göremediğimizde
            // hangi çağrının ne döndürdüğü buradan anlaşılır.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { LogLine("GÖRÜNÜM: " + Native.GlassDiagnostics); }
                catch { }
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            SetupHotkeys();
            StartDesktopWatcher();
            SetupTray();
            if (Config.DoubleClickHide) InstallMouseHook();
            ApplyPageVisibility();

            // Kayıt defterindeki gerçekle eşitle: kurulum sihirbazı da bu
            // anahtarı yazabiliyor; ayrıca program taşınmışsa yol eskimiştir.
            if (IsStartupRegistered())
            {
                Config.StartWithWindows = true;
                SetStartup(true);                 // yolu tazele
            }
            else if (Config.StartWithWindows) SetStartup(true);

            if (_configLoadFailed)
                MessageBox.Show(
                    "Ayar dosyası okunamadı, bu yüzden üzerine yazılmadı.\n\n" +
                    "Bozuk kopya aynı klasörde 'config.bozuk-*.txt' adıyla saklandı:\n" + BaseDir,
                    "Modern Fences", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void OnDispatcherError(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogError(e.Exception);
            e.Handled = true;                 // uygulama çökmesin
            if (_errorPopups >= 3) return;    // aynı hata tekrarlıyorsa sessizce kaydet
            _errorPopups++;
            try
            {
                MessageBox.Show(
                    "Beklenmeyen bir hata oluştu, ayrıntısı kaydedildi:\n" + LogPath +
                    "\n\n" + e.Exception.Message,
                    "Modern Fences", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { }
        }

        /// <summary>Tanılama satırı: hata.log'a tarihle yazar.</summary>
        public static void LogLine(string text)
        {
            try
            {
                Directory.CreateDirectory(BaseDir);
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
            }
            catch { }
        }

        // =================================================================
        //  BUZLU CAM: duvar kâğıdının bulanık kopyası
        // =================================================================
        // Çitler HWND_BOTTOM'da durur; arkalarında pencere yoktur, yalnızca
        // masaüstü vardır. DWM'in blur'ü arkadaki PENCERELERİ bulanıklaştırır,
        // duvar kâğıdı o katmana dahil değildir — bu yüzden API başarı dönse
        // bile ekranda hiçbir şey değişmiyordu. Gerçek Fences'in yaptığı gibi
        // duvar kâğıdını bir kez bulanıklaştırıp her pencerenin zeminine
        // kendi konumuna denk gelen parçayı koyuyoruz.

        /// <summary>Bulanıklaştırılmış duvar kâğıdı (dondurulmuş, paylaşılır).</summary>
        public static ImageSource BlurredWallpaper;

        /// <summary>Bulanık kopyanın DIP başına piksel oranı.</summary>
        public static string WallDiagnostics = "(henüz kurulmadı)";
        public static double WallScale = 0.34;

        /// <summary>Sanal ekranın sol-üst köşesi (DIP).</summary>
        public static double WallLeft, WallTop;

        /// <summary>Duvar kâğıdı yeniden kurulduğunda pencereler haber alır.</summary>
        public static event Action WallpaperRefreshed;

        private string _wallSignature;
        private DispatcherTimer _wallWatch;
        private DateTime _wallFastUntil;

        /// <summary>
        /// Duvar kâğıdı değişimini bekler. Windows yeni duvar kâğıdını arka
        /// planda yeniden kodladığı için olay geldiği anda dosya HÂLÂ ESKİDİR;
        /// tek seferlik okuma eski görüntüyü yakalayıp öyle bırakıyordu.
        /// Burada dosya gerçekten değişene kadar (en çok ~12 sn) bakılır.
        /// </summary>
        public void ScheduleWallpaperRebuild()
        {
            // Hızlı kipe geç: değişim olayı geldiğinde Windows yeni duvar
            // kâğıdını henüz yazmamış olabiliyor.
            _wallFastUntil = DateTime.UtcNow.AddSeconds(20);
            if (_wallWatch != null) _wallWatch.Interval = TimeSpan.FromMilliseconds(400);
            CheckWallpaperChanged();
        }

        /// <summary>
        /// Duvar kâğıdı değişimini SÜREKLİ yoklar. Olaylara güvenilemiyor:
        /// Windows Spotlight ve slayt gösterisi görüntüyü hiçbir bildirim
        /// göndermeden değiştirebiliyor, elle değişimde de dosya olaydan
        /// saniyeler sonra yazılıyor. Yoklama yalnızca birkaç dosyanın
        /// tarih/boyut bilgisine bakar, ucuzdur.
        /// </summary>
        private void StartWallpaperWatch()
        {
            if (_wallWatch != null) return;
            _wallWatch = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(400)
            };
            _wallFastUntil = DateTime.UtcNow.AddSeconds(20);
            _wallWatch.Tick += (s, e) =>
            {
                if (DateTime.UtcNow > _wallFastUntil &&
                    _wallWatch.Interval < TimeSpan.FromSeconds(3))
                    _wallWatch.Interval = TimeSpan.FromSeconds(3);
                CheckWallpaperChanged();
            };
            _wallWatch.Start();
        }

        private void CheckWallpaperChanged()
        {
            try
            {
                if (Native.GetWallpaperSignature() != _wallSignature) BuildWallpaper();
            }
            catch (Exception ex) { LogError(ex); }
        }

        private static string _tempWall;

        /// <summary>
        /// Duvar kâğıdını her çağrıda YENİ bir geçici ada kopyalar; böylece
        /// WPF'in URI önbelleği hiç devreye girmez. Bir önceki kopya silinir.
        /// </summary>
        private static string CopyToTempWallpaper(string source)
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "ModernFences");
                Directory.CreateDirectory(dir);

                // Eskiyenleri topla (uygulama çökmüşse kalmış olabilir)
                try
                {
                    foreach (var old in Directory.GetFiles(dir, "wall_*.img"))
                        if (!string.Equals(old, _tempWall, StringComparison.OrdinalIgnoreCase))
                            TryDelete(old);
                }
                catch { }

                string dest = Path.Combine(dir,
                    "wall_" + DateTime.UtcNow.Ticks.ToString() + ".img");

                // Explorer dosyayı açık tutuyor olabilir: paylaşım kipi geniş.
                using (var fs = new FileStream(source, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var outFs = new FileStream(dest, FileMode.Create, FileAccess.Write,
                           FileShare.None))
                {
                    fs.CopyTo(outFs);
                }
                if (new FileInfo(dest).Length < 1024) { TryDelete(dest); return null; }

                TryDelete(_tempWall);
                _tempWall = dest;
                return dest;
            }
            catch { return null; }
        }

        private static void TryDelete(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        public void BuildWallpaper()
        {
            try
            {
                _wallSignature = Native.GetWallpaperSignature();
                double vw = SystemParameters.VirtualScreenWidth;
                double vh = SystemParameters.VirtualScreenHeight;
                WallLeft = SystemParameters.VirtualScreenLeft;
                WallTop = SystemParameters.VirtualScreenTop;
                if (vw < 1 || vh < 1) return;

                int pw = (int)Math.Max(1, Math.Round(vw * WallScale));
                int ph = (int)Math.Max(1, Math.Round(vh * WallScale));

                BitmapSource src = null;
                var cands = Native.GetWallpaperCandidates();
                WallDiagnostics = "aday=" + cands.Count;
                string used = null, lastErr = null;

                // StreamSource KULLANILMAZ. v1.4.0'da UriSource ile cam
                // çalışıyordu; 1.4.1'de akışa geçince bir daha gelmedi.
                // Bayatlama sorunu (Windows duvar kâğıdını hep aynı
                // TranscodedWallpaper yoluna yazar, WPF'in URI önbelleği de
                // eski görüntüyü geri verir) dosyayı HER SEFERİNDE yeni bir
                // geçici ada kopyalayarak çözülür: yol her defasında farklı
                // olduğu için önbellek hiç devreye girmez.
                foreach (var cand in cands)
                {
                    string temp = null;
                    try
                    {
                        temp = CopyToTempWallpaper(cand);
                        if (temp == null) continue;

                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.UriSource = new Uri(temp);
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        // Tam çözünürlükte yüklemeye gerek yok: zaten bulanıklaşacak.
                        bi.DecodePixelWidth = pw;
                        bi.EndInit();
                        bi.Freeze();
                        if (bi.PixelWidth < 2 || bi.PixelHeight < 2) continue;

                        src = bi;
                        used = cand;
                        WallDiagnostics += ", görüntü=" + bi.PixelWidth + "x" + bi.PixelHeight;
                        break;
                    }
                    catch (Exception ex) { lastErr = ex.GetType().Name + " (" + Path.GetFileName(cand) + ")"; }
                    finally
                    {
                        // OnLoad ile görüntü belleğe alındı; dosya artık gereksiz.
                        if (temp != null && src == null) TryDelete(temp);
                    }
                }
                WallDiagnostics += ", yol=" + (used ?? "(okunabilen dosya yok)");
                if (used == null && lastErr != null) WallDiagnostics += " son hata=" + lastErr;

                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Native.GetDesktopColor()), null,
                        new Rect(0, 0, pw, ph));
                    if (src != null)
                    {
                        // Duvar kâğıdı biçimi (doldur/sığdır/döşe) burada
                        // yaklaşık olarak "doldur" kabul edilir.
                        double sx = pw / (double)src.PixelWidth;
                        double sy = ph / (double)src.PixelHeight;
                        double k = Math.Max(sx, sy);
                        double dw = src.PixelWidth * k, dh = src.PixelHeight * k;
                        dc.DrawImage(src, new Rect((pw - dw) / 2, (ph - dh) / 2, dw, dh));
                    }
                }
                // Küçültülmüş kopyada küçük yarıçap, tam boyda büyük yarıçapla
                // aynı görünür ve çok daha hızlıdır.
                visual.Effect = new BlurEffect
                {
                    Radius = 14,
                    KernelType = KernelType.Gaussian,
                    RenderingBias = RenderingBias.Performance
                };

                // RenderTargetBitmap, KENDİSİNE VERİLEN görselin Effect'ini
                // uygulamaz; bir kapsayıcıya alınınca çocuk olarak işlenir
                // ve bulanıklık gerçekten uygulanır.
                var host = new ContainerVisual();
                host.Children.Add(visual);

                var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(host);
                rtb.Freeze();
                BlurredWallpaper = rtb;
                WallDiagnostics += ", cam=" + pw + "x" + ph + " TAMAM";
                LogLine("DUVAR KÂĞIDI: " + WallDiagnostics);

                var h = WallpaperRefreshed;
                if (h != null) h();
            }
            catch (Exception ex)
            {
                WallDiagnostics += " — HATA: " + ex.GetType().Name + ": " + ex.Message;
                LogLine("DUVAR KÂĞIDI: " + WallDiagnostics);
                LogError(ex);
            }
        }

        public static void LogError(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(BaseDir);
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " +
                    ex.GetType().Name + ": " + ex.Message + Environment.NewLine +
                    ex.StackTrace + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }

        // ================= TEPSİ (TRAY) SİMGESİ =================
        private void SetupTray()
        {
            try
            {
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("Çitlerde Ara (Ctrl+Alt+Space)").Click += (s, e) => ShowQuickSearch();
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("Tümünü Göster").Click += (s, e) => ShowAllFences();
                menu.Items.Add("Tümünü Gizle").Click += (s, e) => HideAllFences();
                menu.Items.Add("Yeni Pencere").Click += (s, e) => NewFence();

                // Sayfa alt menüsü
                var pageMenu = new Forms.ToolStripMenuItem("Masaüstü Sayfası");
                for (int i = 0; i < 5; i++)
                {
                    int pg = i;
                    var it = new Forms.ToolStripMenuItem("Sayfa " + (pg + 1));
                    it.Click += (s, e) => ShowPage(pg);
                    pageMenu.DropDownItems.Add(it);
                }
                menu.Items.Add(pageMenu);

                menu.Items.Add("Anlık Görüntü…").Click += (s, e) =>
                    SnapshotDialog.Show(this);

                menu.Items.Add("Yetim Öğeleri Kurtar…").Click += (s, e) =>
                {
                    int n = RecoverOrphanStores();
                    MessageBox.Show(
                        n == 0
                            ? "Sahipsiz öğe bulunamadı."
                            : n + " öğe masaüstüne kurtarıldı.",
                        "Modern Fences");
                };

                var dbl = new Forms.ToolStripMenuItem("Masaüstüne çift tıkla gizle")
                {
                    Checked = Config.DoubleClickHide,
                    CheckOnClick = true
                };
                dbl.Click += (s, e) =>
                {
                    Config.DoubleClickHide = dbl.Checked;
                    if (dbl.Checked) InstallMouseHook(); else RemoveMouseHook();
                    SaveConfig();
                };
                menu.Items.Add(dbl);

                // Deneysel: çitleri masaüstü penceresinin içine alır.
                // "Masaüstünü göster" onları gizleyemez ve hiçbir pencerenin
                // önüne çıkamazlar. Girdi/sürükle-bırak davranışı Windows
                // sürümüne göre değişebildiği için varsayılan kapalı.
                var pin = new Forms.ToolStripMenuItem("Masaüstüne sabitle (deneysel)")
                {
                    Checked = Config.PinToDesktop,
                    CheckOnClick = true
                };
                pin.Click += (s, e) =>
                {
                    Config.PinToDesktop = pin.Checked;
                    ApplyDesktopPinAll();
                    SaveConfig();
                };
                menu.Items.Add(pin);

                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("Çıkış").Click += (s, e) => ExitApp();

                _tray = new Forms.NotifyIcon
                {
                    Text = "Modern Fences",
                    Icon = MakeTrayIcon(),
                    Visible = true,
                    ContextMenuStrip = menu
                };
                _tray.DoubleClick += (s, e) => ToggleHideAll();
            }
            catch { }
        }

        // Sayfa ve sekme kurallarına uyarak göster/gizle
        private void ShowAllFences()
        {
            _allHidden = false;
            ApplyPageVisibility();
        }

        private void HideAllFences()
        {
            _allHidden = true;
            ApplyPageVisibility();
        }

        // Çıkış: bekleyen kayıt varsa önce onu diske yaz
        public void ExitApp()
        {
            FlushPendingSave();
            Shutdown();
        }

        private void FlushPendingSave()
        {
            try { if (_saveTimer != null) _saveTimer.Stop(); } catch { }
            SaveConfig();
        }

        private static Drawing.Icon MakeTrayIcon()
        {
            using (var bmp = new Drawing.Bitmap(32, 32))
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Drawing.Color.Transparent);
                using (var b = new Drawing.SolidBrush(Drawing.Color.FromArgb(59, 130, 246)))
                    g.FillRectangle(b, 3, 5, 26, 22);
                using (var b = new Drawing.SolidBrush(Drawing.Color.White))
                {
                    g.FillRectangle(b, 7, 10, 7, 5);
                    g.FillRectangle(b, 18, 10, 7, 5);
                    g.FillRectangle(b, 7, 18, 7, 5);
                    g.FillRectangle(b, 18, 18, 7, 5);
                }
                // GetHicon handle'ı GDI'dan gelir; kopyasını alıp handle'ı serbest bırak
                IntPtr h = bmp.GetHicon();
                try
                {
                    using (var tmp = Drawing.Icon.FromHandle(h))
                        return (Drawing.Icon)tmp.Clone();
                }
                finally { Native.DestroyIconHandle(h); }
            }
        }

        public IEnumerable<FenceData> AllFences { get { return Config.Fences; } }

        public void RefreshFence(string id)
        {
            foreach (var w in _windows)
                if (w.Data.Id == id) { w.ReloadItems(); break; }
        }

        public string StorePathFor(FenceData d)
        {
            string p = Path.Combine(StoreDir, d.Id);
            Directory.CreateDirectory(p);
            return p;
        }

        private void OpenFence(FenceData d)
        {
            var w = new MainWindow(this, d);
            _windows.Add(w);
            w.Closed += (s, e) => _windows.Remove(w);
            w.Show();
        }

        public void NewFence()
        {
            var d = new FenceData
            {
                Title = "YENİ PENCERE",
                X = 240 + _windows.Count * 32,
                Y = 140 + _windows.Count * 32,
                Page = Config.CurrentPage
            };
            lock (_cfgLock) Config.Fences.Add(d);
            OpenFence(d);
            SaveConfig();
        }

        public void RemoveFence(MainWindow window, FenceData d)
        {
            string leftover = null;

            // Portal ise gerçek klasöre DOKUNMA; sadece çiti kaldır.
            if (string.IsNullOrEmpty(d.PortalPath))
            {
                try
                {
                    string store = StorePathFor(d);
                    int failed = 0;
                    failed += MoveAllToDesktop(store);
                    // Tek bir öğe bile taşınamadıysa depoyu SİLME: dosyalar kaybolmasın.
                    if (failed == 0) { try { Directory.Delete(store, true); } catch { } }
                    else leftover = store;
                }
                catch (Exception ex) { LogError(ex); }
            }

            string group = d.GroupId;
            lock (_cfgLock)
            {
                // Bu çiti hedefleyen kuralları da temizle
                Config.Rules.RemoveAll(r => r.TargetId == d.Id);
                Config.Fences.Remove(d);
            }
            SaveConfig();
            window.Close();

            // Gruptan bir sekme gittiyse kalanlardan biri görünür olsun
            if (!string.IsNullOrEmpty(group)) ApplyPageVisibility();

            if (leftover != null)
                MessageBox.Show(
                    "Bazı öğeler masaüstüne taşınamadı (dosya açık olabilir).\n\n" +
                    "Hâlâ şu klasörde duruyorlar:\n" + leftover + "\n\n" +
                    "Tepsi menüsündeki \"Yetim Öğeleri Kurtar\" ile sonra kurtarabilirsin.",
                    "Modern Fences", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Bir depo klasöründeki her şeyi masaüstüne taşır; taşınamayan öğe sayısını döndürür.
        private int MoveAllToDesktop(string store)
        {
            int failed = 0;
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            foreach (var dir in Directory.GetDirectories(store))
            {
                try
                {
                    string dst = Unique(Path.Combine(desktop, Path.GetFileName(dir)), true);
                    SuppressRuleFor(dst);
                    MovePath(dir, dst, true);
                }
                catch (Exception ex) { failed++; LogError(ex); }
            }
            foreach (var file in Directory.GetFiles(store))
            {
                try
                {
                    string dst = Unique(Path.Combine(desktop, Path.GetFileName(file)), false);
                    SuppressRuleFor(dst);
                    MovePath(file, dst, false);
                }
                catch (Exception ex) { failed++; LogError(ex); }
            }
            return failed;
        }

        // Hiçbir çite bağlı olmayan depo klasörlerindeki öğeleri masaüstüne kurtarır.
        public int RecoverOrphanStores()
        {
            int recovered = 0;
            try
            {
                var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                lock (_cfgLock)
                    foreach (var f in Config.Fences) live.Add(f.Id);

                foreach (var dir in Directory.GetDirectories(StoreDir))
                {
                    if (live.Contains(Path.GetFileName(dir))) continue;
                    int before = Directory.GetFiles(dir).Length + Directory.GetDirectories(dir).Length;
                    int failed = MoveAllToDesktop(dir);
                    recovered += before - failed;
                    if (failed == 0) { try { Directory.Delete(dir, true); } catch { } }
                }
            }
            catch (Exception ex) { LogError(ex); }
            return recovered;
        }

        // ---- Kural muafiyeti: uygulamanın masaüstüne koyduğu dosyayı kural geri çekmesin ----
        public void SuppressRuleFor(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            lock (_ruleSkip) { _ruleSkip[path] = DateTime.UtcNow.AddSeconds(30); }
        }

        private bool IsRuleSuppressed(string path)
        {
            lock (_ruleSkip)
            {
                if (_ruleSkip.Count == 0) return false;
                var now = DateTime.UtcNow;
                var dead = new List<string>();
                foreach (var kv in _ruleSkip) if (kv.Value < now) dead.Add(kv.Key);
                foreach (var k in dead) _ruleSkip.Remove(k);
                DateTime until;
                return _ruleSkip.TryGetValue(path, out until) && until >= now;
            }
        }

        // --- Ortak yardımcılar ---
        public static string Unique(string path)
        {
            return Unique(path, Directory.Exists(path));
        }

        // isDir: hedef bir KLASÖR mü? Klasör adında nokta varsa ("proje v1.2")
        // uzantı gibi bölünmemesi için ayrı ele alınır.
        public static string Unique(string path, bool isDir)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return path;
            string dir = Path.GetDirectoryName(path);
            string name = isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
            string ext = isDir ? "" : Path.GetExtension(path);
            int i = 1;
            string candidate;
            do
            {
                candidate = Path.Combine(dir, $"{name} ({i}){ext}");
                i++;
            } while (File.Exists(candidate) || Directory.Exists(candidate));
            return candidate;
        }

        public static string SafeMove(string src, string dst, bool isDir)
        {
            dst = Unique(dst, isDir);
            MovePath(src, dst, isDir);
            return dst;
        }

        // Taşı; aynı disk değilse (Move IOException verir) kopyala+sil ile sürdür.
        public static void MovePath(string src, string dst, bool isDir)
        {
            try
            {
                try
                {
                    if (isDir) Directory.Move(src, dst);
                    else File.Move(src, dst);
                    return;
                }
                catch (IOException) { }                     // farklı disk / sürücü
                catch (UnauthorizedAccessException) { }     // Move izni yok, kopyalama olabilir

                if (isDir)
                {
                    CopyDirectory(src, dst);
                    Directory.Delete(src, true);
                }
                else
                {
                    File.Copy(src, dst, false);
                    File.Delete(src);
                }
            }
            finally
            {
                // Explorer taşınan öğeyi kendiliğinden fark etmiyor; masaüstü
                // simgesi bir süre asılı kalıyordu. Kabuğa açıkça haber ver.
                NotifyShell(src, dst);
            }
        }

        private static void NotifyShell(string src, string dst)
        {
            try
            {
                Native.RefreshFolder(Path.GetDirectoryName(src));
                Native.RefreshFolder(Path.GetDirectoryName(dst));
            }
            catch { }
        }

        private static void CopyDirectory(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), false);
            foreach (var d in Directory.GetDirectories(src))
                CopyDirectory(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        // --- Yapılandırma (harici kütüphane olmadan basit metin biçimi) ---
        public void RequestSave()
        {
            if (_saveTimer == null)
            {
                _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveConfig(); };
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private AppConfig LoadConfig()
        {
            _configLoadFailed = false;

            string[] lines = null;
            string source = ConfigPath;
            try
            {
                if (File.Exists(ConfigPath)) lines = File.ReadAllLines(ConfigPath);
            }
            catch (Exception ex) { LogError(ex); _configLoadFailed = true; }

            // config.txt yok veya okunamadıysa yedeği dene
            if (lines == null || (lines.Length == 0 && File.Exists(BackupPath)))
            {
                try
                {
                    if (File.Exists(BackupPath)) { lines = File.ReadAllLines(BackupPath); source = BackupPath; }
                }
                catch (Exception ex) { LogError(ex); }
            }
            if (lines == null) return new AppConfig();

            var cfg = new AppConfig();
            int bad = ParseConfig(cfg, lines);
            if (bad > 0 || (cfg.Fences.Count == 0 && lines.Length > 3))
            {
                _configLoadFailed = true;
                QuarantineConfig(source);
            }
            return cfg;
        }

        // Bozuk ayar dosyasının bir kopyasını saklar (üzerine yazılsa bile elde kalsın).
        private static void QuarantineConfig(string source)
        {
            try
            {
                if (!File.Exists(source)) return;
                string dst = Path.Combine(BaseDir,
                    "config.bozuk-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
                File.Copy(source, dst, true);
            }
            catch { }
        }

        // Satırları ayrıştırır; okunamayan satır sayısını döndürür (biri bozuksa
        // gerisi yine yüklenir, böylece tek bozuk satır tüm düzeni götürmez).
        private static int ParseConfig(AppConfig cfg, string[] lines)
        {
            int bad = 0;
            foreach (var line in lines)
            {
                try
                {
                    if (line.StartsWith("STARTWITHWINDOWS="))
                    {
                        cfg.StartWithWindows = line.EndsWith("1");
                    }
                    else if (line.StartsWith("CURRENTPAGE="))
                    {
                        cfg.CurrentPage = ParseInt(line.Substring("CURRENTPAGE=".Length), 0);
                    }
                    else if (line.StartsWith("DBLCLICKHIDE="))
                    {
                        cfg.DoubleClickHide = line.EndsWith("1");
                    }
                    else if (line.StartsWith("PINTODESKTOP="))
                    {
                        cfg.PinToDesktop = line.EndsWith("1");
                    }
                    else if (line.StartsWith("RULE|"))
                    {
                        var p = line.Split('|');
                        if (p.Length >= 3)
                            cfg.Rules.Add(new RuleData
                            {
                                Ext = Uri.UnescapeDataString(p[1]),
                                TargetId = p[2],
                                Pattern = p.Length >= 4 ? Uri.UnescapeDataString(p[3]) : ""
                            });
                    }
                    else if (line.StartsWith("ORDER|"))
                    {
                        var p = line.Split('|');
                        if (p.Length >= 3)
                        {
                            FenceData f = null;
                            foreach (var fd2 in cfg.Fences) if (fd2.Id == p[1]) { f = fd2; break; }
                            if (f != null && p[2].Length > 0)
                                foreach (var part in p[2].Split(','))
                                    f.Order.Add(Uri.UnescapeDataString(part));
                        }
                    }
                    else if (line.StartsWith("FENCE|"))
                    {
                        var p = line.Split('|');
                        if (p.Length >= 8)
                        {
                            var fd = new FenceData
                            {
                                Id = p[1],
                                Title = Uri.UnescapeDataString(p[2]),
                                X = ParseInt(p[3], 200),
                                Y = ParseInt(p[4], 120),
                                Width = ParseInt(p[5], 300),
                                Height = ParseInt(p[6], 420),
                                Collapsed = p[7] == "1"
                            };
                            // Yeni alanlar (eski dosyalarda olmayabilir)
                            if (p.Length >= 13)
                            {
                                fd.A = ParseInt(p[8], 51);
                                fd.R = ParseInt(p[9], 0);
                                fd.G = ParseInt(p[10], 0);
                                fd.B = ParseInt(p[11], 0);
                                fd.AutoHide = p[12] == "1";
                            }
                            if (p.Length >= 18)
                            {
                                fd.IconSize = ParseInt(p[13], 36);
                                fd.Corner = ParseInt(p[14], 10);
                                fd.Locked = p[15] == "1";
                                fd.Sort = ParseInt(p[16], 0);
                                fd.PortalPath = Uri.UnescapeDataString(p[17]);
                            }
                            if (p.Length >= 22)
                            {
                                fd.Page = ParseInt(p[18], 0);
                                fd.GroupId = Uri.UnescapeDataString(p[19]);
                                fd.IconTint = p[20] == "1";
                                fd.IconFade = ParseInt(p[21], 100);
                            }
                            if (p.Length >= 23)
                            {
                                fd.ListView = p[22] == "1";
                            }
                            cfg.Fences.Add(fd);
                        }
                        else bad++;
                    }
                }
                catch (Exception ex) { bad++; LogError(ex); }
            }
            return bad;
        }

        public void SaveConfig()
        {
            try
            {
                string text = BuildConfigText();
                string tmp = ConfigPath + ".tmp";
                File.WriteAllText(tmp, text);
                try
                {
                    if (File.Exists(ConfigPath)) File.Replace(tmp, ConfigPath, BackupPath, true);
                    else File.Move(tmp, ConfigPath);
                }
                catch (Exception)
                {
                    // File.Replace her dosya sisteminde çalışmaz: elle sırayla yap
                    try { if (File.Exists(ConfigPath)) File.Copy(ConfigPath, BackupPath, true); } catch { }
                    if (File.Exists(ConfigPath)) File.Delete(ConfigPath);
                    File.Move(tmp, ConfigPath);
                }
            }
            catch (Exception ex) { LogError(ex); }
        }

        private string BuildConfigText()
        {
            lock (_cfgLock)
            {
                var sb = new StringBuilder();
                sb.AppendLine("STARTWITHWINDOWS=" + (Config.StartWithWindows ? "1" : "0"));
                sb.AppendLine("CURRENTPAGE=" + Config.CurrentPage);
                sb.AppendLine("DBLCLICKHIDE=" + (Config.DoubleClickHide ? "1" : "0"));
                sb.AppendLine("PINTODESKTOP=" + (Config.PinToDesktop ? "1" : "0"));
                foreach (var f in Config.Fences)
                {
                    sb.AppendLine(string.Join("|",
                        "FENCE",
                        f.Id,
                        Uri.EscapeDataString(f.Title ?? ""),
                        f.X.ToString(),
                        f.Y.ToString(),
                        f.Width.ToString(),
                        f.Height.ToString(),
                        f.Collapsed ? "1" : "0",
                        f.A.ToString(),
                        f.R.ToString(),
                        f.G.ToString(),
                        f.B.ToString(),
                        f.AutoHide ? "1" : "0",
                        f.IconSize.ToString(),
                        f.Corner.ToString(),
                        f.Locked ? "1" : "0",
                        f.Sort.ToString(),
                        Uri.EscapeDataString(f.PortalPath ?? ""),
                        f.Page.ToString(),
                        Uri.EscapeDataString(f.GroupId ?? ""),
                        f.IconTint ? "1" : "0",
                        f.IconFade.ToString(),
                        f.ListView ? "1" : "0"));
                }
                foreach (var r in Config.Rules)
                {
                    sb.AppendLine(string.Join("|",
                        "RULE", Uri.EscapeDataString(r.Ext ?? ""), r.TargetId ?? "",
                        Uri.EscapeDataString(r.Pattern ?? "")));
                }
                // Elle sıra her zaman saklanır: sıralama türü değişip geri dönülürse kaybolmasın
                foreach (var f in Config.Fences)
                {
                    if (f.Order == null || f.Order.Count == 0) continue;
                    var esc = new List<string>();
                    foreach (var n in f.Order) esc.Add(Uri.EscapeDataString(n));
                    sb.AppendLine("ORDER|" + f.Id + "|" + string.Join(",", esc));
                }
                return sb.ToString();
            }
        }

        private static int ParseInt(string s, int def)
        {
            int v;
            return int.TryParse(s, out v) ? v : def;
        }

        // --- Windows ile başlat (kayıt defteri Run anahtarı) ---
        public static bool IsStartupRegistered()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return key != null && key.GetValue("ModernFences") != null;
                }
            }
            catch { return false; }
        }

        public void SetStartup(bool on)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    string exe = Process.GetCurrentProcess().MainModule.FileName;
                    if (on) key.SetValue("ModernFences", "\"" + exe + "\"");
                    else key.DeleteValue("ModernFences", false);
                }
            }
            catch { }
        }

        // ================= GLOBAL KISAYOL TUŞLARI (Peek / Hızlı gizle) =========
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const uint MOD_ALT = 1, MOD_CONTROL = 2;
        private const int WM_HOTKEY = 0x0312;
        private const int HK_HIDE = 1, HK_PEEK = 2, HK_SEARCH = 3;
        private HwndSource _hotkeySource;

        private void SetupHotkeys()
        {
            try
            {
                var parms = new HwndSourceParameters("MF_Hotkeys")
                {
                    Width = 0,
                    Height = 0,
                    ParentWindow = new IntPtr(-3), // HWND_MESSAGE (yalnızca mesaj penceresi)
                    WindowStyle = 0
                };
                _hotkeySource = new HwndSource(parms);
                _hotkeySource.AddHook(HotkeyHook);
                _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
                // Ctrl+Alt+H = tümünü gizle/göster,  Ctrl+Alt+F = öne getir (peek),  Ctrl+Alt+Space = hızlı arama
                RegisterHotKey(_hotkeySource.Handle, HK_HIDE, MOD_CONTROL | MOD_ALT, 0x48);
                RegisterHotKey(_hotkeySource.Handle, HK_PEEK, MOD_CONTROL | MOD_ALT, 0x46);
                RegisterHotKey(_hotkeySource.Handle, HK_SEARCH, MOD_CONTROL | MOD_ALT, 0x20);
            }
            catch { }
        }

        private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
            {
                Dispatcher.BeginInvoke(new Action(RestoreAfterExplorerRestart),
                    DispatcherPriority.Background);
            }
            if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == HK_HIDE) { ToggleHideAll(); handled = true; }
                else if (id == HK_PEEK) { PeekAll(); handled = true; }
                else if (id == HK_SEARCH) { ShowQuickSearch(); handled = true; }
            }
            return IntPtr.Zero;
        }

        public void ShowQuickSearch()
        {
            QuickSearchDialog.Show(this);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessageW(string name);
        private uint _taskbarCreated;

        /// <summary>
        /// Explorer çökerse masaüstü penceresi yeniden oluşur ve ona
        /// sabitlenmiş çitler yok olur. Bu ileti geldiğinde eksik çitler
        /// yeniden açılır, duranlar yeniden sabitlenir.
        /// </summary>
        private void RestoreAfterExplorerRestart()
        {
            try
            {
                foreach (var d in Config.Fences.ToArray())
                {
                    bool live = false;
                    foreach (var w in _windows)
                        if (ReferenceEquals(w.Data, d)) { live = true; break; }
                    if (!live) OpenFence(d);
                }
                foreach (var w in _windows.ToArray()) w.ApplyDesktopPin();
                ApplyPageVisibility();
            }
            catch (Exception ex) { LogError(ex); }
        }

        public void ApplyDesktopPinAll()
        {
            foreach (var w in _windows.ToArray()) w.ApplyDesktopPin();
        }

        public void ToggleHideAll()
        {
            if (_allHidden) ShowAllFences();
            else HideAllFences();
        }

        public void PeekAll()
        {
            foreach (var w in _windows) w.Peek(true);
            if (_peekTimer == null)
            {
                _peekTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _peekTimer.Tick += (s, e) =>
                {
                    _peekTimer.Stop();
                    foreach (var w in _windows) w.Peek(false);
                };
            }
            _peekTimer.Stop();   // üst üste basılırsa süre baştan başlar
            _peekTimer.Start();
        }

        // ================= OTOMATİK KURALLAR (masaüstü izleyici) ===============
        private FileSystemWatcher _desktopWatcher;

        public void StartDesktopWatcher()
        {
            try
            {
                if (Config.Rules.Count == 0) return; // kural yoksa izleme
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                _desktopWatcher = new FileSystemWatcher(desktop)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                _desktopWatcher.Created += (s, e) => OnDesktopNew(e.FullPath);
                _desktopWatcher.Renamed += (s, e) => OnDesktopNew(e.FullPath);
            }
            catch { }
        }

        public void RestartDesktopWatcher()
        {
            try { if (_desktopWatcher != null) { _desktopWatcher.Dispose(); _desktopWatcher = null; } }
            catch { }
            StartDesktopWatcher();
        }

        private void OnDesktopNew(string path)
        {
            // Watcher arka plan iş parçacığında çalışır.
            try
            {
                if (Directory.Exists(path)) return; // sadece dosyalar

                // Uygulamanın kendi koyduğu dosyayı ("Masaüstüne Çıkar") geri çekme
                if (IsRuleSuppressed(path)) return;

                // Listeler UI tarafında değişebilir: kopya üzerinde çalış
                RuleData[] rules;
                FenceData[] fences;
                lock (_cfgLock)
                {
                    rules = Config.Rules.ToArray();
                    fences = Config.Fences.ToArray();
                }

                RuleData rule = null;
                foreach (var r in rules)
                    if (RuleMatches(r, path)) { rule = r; break; }
                if (rule == null) return;

                FenceData target = null;
                foreach (var f in fences)
                    if (f.Id == rule.TargetId && string.IsNullOrEmpty(f.PortalPath)) { target = f; break; }
                if (target == null) return;

                string store = StorePathFor(target);
                string dst = Unique(Path.Combine(store, Path.GetFileName(path)), false);

                // Dosya yeni oluşmuş olabilir, kilitliyse birkaç kez dene
                bool moved = false;
                for (int i = 0; i < 6 && !moved; i++)
                {
                    try { MovePath(path, dst, false); moved = true; }
                    catch { System.Threading.Thread.Sleep(300); }
                }
                if (!moved) return;

                string tid = target.Id;
                Dispatcher.BeginInvoke(new Action(() => RefreshFence(tid)));
            }
            catch (Exception ex) { LogError(ex); }
        }

        // Şu an masaüstünde DURAN dosyaları kurallara göre yerleştir
        public int OrganizeExistingDesktop()
        {
            int moved = 0;
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                RuleData[] rules;
                FenceData[] fences;
                lock (_cfgLock)
                {
                    rules = Config.Rules.ToArray();
                    fences = Config.Fences.ToArray();
                }

                foreach (var file in Directory.GetFiles(desktop))
                {
                    RuleData rule = null;
                    foreach (var r in rules)
                        if (RuleMatches(r, file)) { rule = r; break; }
                    if (rule == null) continue;

                    FenceData target = null;
                    foreach (var f in fences)
                        if (f.Id == rule.TargetId && string.IsNullOrEmpty(f.PortalPath)) { target = f; break; }
                    if (target == null) continue;

                    string dst = Unique(Path.Combine(StorePathFor(target), Path.GetFileName(file)), false);
                    try { MovePath(file, dst, false); moved++; RefreshFence(target.Id); }
                    catch (Exception ex) { LogError(ex); }
                }
            }
            catch (Exception ex) { LogError(ex); }
            return moved;
        }

        // Bir kural bu yola uyuyor mu? (uzantı ve/veya ad kalıbı)
        private static bool RuleMatches(RuleData r, string path)
        {
            bool hasExt = !string.IsNullOrEmpty(r.Ext);
            bool hasPat = !string.IsNullOrEmpty(r.Pattern);
            if (!hasExt && !hasPat) return false;
            if (hasExt && !string.Equals(r.Ext, Path.GetExtension(path),
                    StringComparison.OrdinalIgnoreCase)) return false;
            if (hasPat && !WildcardMatch(r.Pattern, Path.GetFileName(path))) return false;
            return true;
        }

        private static bool WildcardMatch(string pattern, string text)
        {
            try
            {
                string rx = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
                    .Replace("\\*", ".*").Replace("\\?", ".") + "$";
                return System.Text.RegularExpressions.Regex.IsMatch(text, rx,
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            catch { return false; }
        }

        // ================= MASAÜSTÜ SAYFALARI + SEKME GÖRÜNÜRLÜĞÜ =================
        public void ApplyPageVisibility()
        {
            var shownGroups = new HashSet<string>();
            foreach (var w in _windows)
            {
                var d = w.Data;
                bool vis = !_allHidden && d.Page == Config.CurrentPage;
                if (vis && !string.IsNullOrEmpty(d.GroupId))
                {
                    if (shownGroups.Contains(d.GroupId)) vis = false;   // grupta tek üye görünür
                    else shownGroups.Add(d.GroupId);
                }
                if (vis) w.Show(); else w.Hide();
                w.RefreshTabs();
            }
        }

        public void ShowPage(int page)
        {
            Config.CurrentPage = page;
            _allHidden = false;
            ApplyPageVisibility();
            SaveConfig();
        }

        // ================= ANLIK GÖRÜNTÜ (SNAPSHOT) =================
        private static readonly string SnapshotsDir = Path.Combine(BaseDir, "Snapshots");

        public void SaveSnapshot(string name)
        {
            try
            {
                Directory.CreateDirectory(SnapshotsDir);
                SaveConfig();
                File.Copy(ConfigPath, Path.Combine(SnapshotsDir, name + ".txt"), true);
            }
            catch { }
        }

        public List<string> GetSnapshots()
        {
            var list = new List<string>();
            try
            {
                if (Directory.Exists(SnapshotsDir))
                    foreach (var f in Directory.GetFiles(SnapshotsDir, "*.txt"))
                        list.Add(Path.GetFileNameWithoutExtension(f));
            }
            catch { }
            return list;
        }

        public void DeleteSnapshot(string name)
        {
            try { File.Delete(Path.Combine(SnapshotsDir, name + ".txt")); } catch { }
        }

        public void RestoreSnapshot(string name)
        {
            try
            {
                string snap = Path.Combine(SnapshotsDir, name + ".txt");
                if (!File.Exists(snap)) return;
                File.Copy(snap, ConfigPath, true);
                ReloadAll();
            }
            catch { }
        }

        public void ReloadAll()
        {
            foreach (var w in _windows.ToArray()) w.Close();
            _windows.Clear();
            Config = LoadConfig();
            if (Config.Fences.Count == 0) Config.Fences.Add(new FenceData());
            foreach (var d in Config.Fences.ToArray()) OpenFence(d);
            ApplyPageVisibility();
            RestartDesktopWatcher();
        }

        // ================= SEKMELER =================
        // Bir gruptaki üyeleri döndürür
        public List<FenceData> GroupMembers(string groupId)
        {
            var list = new List<FenceData>();
            if (string.IsNullOrEmpty(groupId)) return list;
            foreach (var f in Config.Fences)
                if (f.GroupId == groupId) list.Add(f);
            return list;
        }

        // Gruptaki hedef sekmeyi göster, diğerlerini gizle (aynı konum/boyutta)
        public void ShowTab(string groupId, string targetId, double x, double y, double w, double h)
        {
            foreach (var win in _windows)
            {
                if (win.Data.GroupId != groupId) continue;
                if (win.Data.Id == targetId)
                {
                    win.Data.X = (int)x; win.Data.Y = (int)y;
                    win.Data.Width = (int)w; win.Data.Height = (int)h;
                    win.SetBoundsFromData();
                    win.Show();
                    win.RefreshTabs();
                }
                else win.Hide();
            }
            SaveConfig();
        }

        // Yeni sekme: kaynağın grubuna yeni bir çit ekle
        public void AddTab(FenceData source, double x, double y, double w, double h)
        {
            if (string.IsNullOrEmpty(source.GroupId))
                source.GroupId = Guid.NewGuid().ToString("N");
            var d = new FenceData
            {
                Title = "SEKME",
                GroupId = source.GroupId,
                Page = source.Page,
                X = (int)x, Y = (int)y, Width = (int)w, Height = (int)h
            };
            lock (_cfgLock) Config.Fences.Add(d);
            OpenFence(d);
            ShowTab(source.GroupId, d.Id, x, y, w, h);
            SaveConfig();
        }

        // Sekmeyi gruptan ayır: kalan sekmelerden biri yeniden görünür olmalı,
        // yoksa gizli kalıp erişilemez hâle geliyordu.
        public void DetachTab(FenceData d)
        {
            lock (_cfgLock) d.GroupId = "";
            SaveConfig();
            ApplyPageVisibility();
        }

        // ---- Kurallar (kilitli erişim) ----
        public void AddRule(RuleData r)
        {
            lock (_cfgLock) Config.Rules.Add(r);
            SaveConfig();
            RestartDesktopWatcher();
        }

        public void RemoveRuleAt(int index)
        {
            lock (_cfgLock)
            {
                if (index < 0 || index >= Config.Rules.Count) return;
                Config.Rules.RemoveAt(index);
            }
            SaveConfig();
            RestartDesktopWatcher();
        }

        // ================= MASAÜSTÜNE ÇİFT TIK → GİZLE =================
        [DllImport("user32.dll")]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder buf, int max);
        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
        private LowLevelMouseProc _mouseProc;
        private IntPtr _mouseHook = IntPtr.Zero;
        private int _lastDownTick;
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;

        private void InstallMouseHook()
        {
            try
            {
                if (_mouseHook != IntPtr.Zero) return;
                _mouseProc = MouseHookProc;
                _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc,
                    GetModuleHandle(null), 0);
            }
            catch { }
        }

        private void RemoveMouseHook()
        {
            try
            {
                if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
            }
            catch { }
        }

        private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && wParam.ToInt32() == WM_LBUTTONDOWN && Config.DoubleClickHide)
                {
                    int now = Environment.TickCount;
                    if (now - _lastDownTick <= (int)GetDoubleClickTime())
                    {
                        _lastDownTick = 0;
                        if (IsDesktopUnderCursor())
                            Dispatcher.BeginInvoke(new Action(ToggleHideAll));
                    }
                    else _lastDownTick = now;
                }
            }
            catch { }
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private static bool IsDesktopUnderCursor()
        {
            try
            {
                POINT p;
                if (!GetCursorPos(out p)) return false;
                IntPtr h = WindowFromPoint(p);
                var sb = new System.Text.StringBuilder(64);
                GetClassName(h, sb, sb.Capacity);
                string cls = sb.ToString();
                return cls == "SysListView32" || cls == "SHELLDLL_DefView" ||
                       cls == "Progman" || cls == "WorkerW";
            }
            catch { return false; }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // Pencere menüsündeki "Çık" da dahil, her çıkışta son düzen diske yazılsın
            try { if (Config != null) FlushPendingSave(); } catch { }
            try
            {
                if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
                if (_hotkeySource != null)
                {
                    UnregisterHotKey(_hotkeySource.Handle, HK_HIDE);
                    UnregisterHotKey(_hotkeySource.Handle, HK_PEEK);
                    UnregisterHotKey(_hotkeySource.Handle, HK_SEARCH);
                    _hotkeySource.Dispose();
                }
                if (_desktopWatcher != null) _desktopWatcher.Dispose();
                if (_tray != null)
                {
                    _tray.Visible = false;
                    var ico = _tray.Icon;
                    _tray.Dispose();
                    if (ico != null) ico.Dispose();
                }
                if (_instanceMutex != null)
                {
                    try { _instanceMutex.ReleaseMutex(); } catch { }
                    _instanceMutex.Dispose();
                    _instanceMutex = null;
                }
            }
            catch { }
            base.OnExit(e);
        }
    }

    // =====================================================================
    //  WINDOWS API YARDIMCILARI (buzlu cam + gerçek ikon) — ekstra referans yok
    // =====================================================================
    internal static class Native
    {
        // --- Buzlu cam (blur) ---
        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public int GradientColor;
            public int AnimationId;
        }

        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_ENABLE_BLURBEHIND = 3;
        private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        // --- DWM: Windows 11 akrilik arka plan + gerçek yuvarlak köşe ---
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int Left, Right, Top, Bottom;
        }

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWA_MICA_EFFECT = 1029;   // Win11 21H2'de belgesiz

        private const int DWMSBT_TRANSIENTWINDOW = 3; // akrilik
        private const int DWMWCP_DONOTROUND = 1;
        private const int DWMWCP_ROUND = 2;
        private const int DWMWCP_ROUNDSMALL = 3;

        private static readonly int OsBuild = Environment.OSVersion.Version.Build;
        private static bool IsWin11 { get { return OsBuild >= 22000; } }

        private static bool IsWin11_22H2 { get { return OsBuild >= 22621; } }

        private static bool TrySetDwm(IntPtr hwnd, int attr, int value)
        {
            try { return DwmSetWindowAttribute(hwnd, attr, ref value, sizeof(int)) == 0; }
            catch { return false; }
        }

        // --- Masaüstü widget'ı: pencereyi diğer programların ALTINDA tut ---
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;  // Alt+Tab'da görünmesin
        private const int WS_EX_NOACTIVATE = 0x08000000;  // öne gelip odağı çalmasın
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        public static void MakeDesktopWidget(IntPtr hwnd)
        {
            try
            {
                // TOOLWINDOW: Alt+Tab'da görünmez. (NOACTIVATE eklemiyoruz;
                // sürükleme/tıklama sorunsuz kalsın. Alta itmeyi WM_WINDOWPOSCHANGING yapıyor.)
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
                SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        /// <summary>
        /// Gerçek buzlu cam + yuvarlak köşe. Dönen değer, pencerenin DWM
        /// tarafından yuvarlatıldığı yarıçaptır (px); WPF kenarlığı buna
        /// uydurulmalı, yoksa dışta köşeli bir dikdörtgen, içte ikinci bir
        /// yuvarlak köşe görünür. 0 = cam uygulanamadı (opak çizilmeli).
        /// </summary>
        /// <summary>Son cam denemesinin ayrıntısı; hata.log'a yazılır.</summary>
        public static string GlassDiagnostics = "(henüz uygulanmadı)";

        public static int ApplyGlass(IntPtr hwnd, int cornerPx, out bool glass)
        {
            TrySetDwm(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, 1);

            // Buzlu cam: AccentPolicy. DWM'in Mica/Akrilik arka planı (
            // DWMWA_SYSTEMBACKDROP_TYPE) en alta sabitlenmiş, WS_EX_TOOLWINDOW
            // bir pencerede çizilmiyor; bu yol hem Windows 10'da hem 11'de çalışır.
            int accentUsed = IsWin11 ? ACCENT_ENABLE_ACRYLICBLURBEHIND : ACCENT_ENABLE_BLURBEHIND;
            glass = EnableAccentBlur(hwnd, accentUsed);
            if (!glass && accentUsed != ACCENT_ENABLE_BLURBEHIND)
            {
                accentUsed = ACCENT_ENABLE_BLURBEHIND;
                glass = EnableAccentBlur(hwnd, accentUsed);
            }

            if (glass)
            {
                // İstemci alanının tamamı cam olsun.
                try
                {
                    var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    DwmExtendFrameIntoClientArea(hwnd, ref m);
                }
                catch { }
            }

            // Köşeler: DWM yalnızca üç durum sunar, ama kırpması kenar
            // yumuşatmalı. Kullanıcının px değeri bu üçüne eşlenir.
            int radius = 0;
            int pref = 0;
            if (IsWin11)
            {
                pref = cornerPx <= 0 ? DWMWCP_DONOTROUND
                     : (cornerPx <= 6 ? DWMWCP_ROUNDSMALL : DWMWCP_ROUND);
                if (TrySetDwm(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, pref))
                    radius = pref == DWMWCP_ROUND ? 8 : (pref == DWMWCP_ROUNDSMALL ? 4 : 0);
                else pref = -1;
            }

            GlassDiagnostics = "OS build=" + OsBuild
                + ", accentState=" + accentUsed
                + ", lastAccentResult=" + _lastAccentResult
                + ", glass=" + glass
                + ", cornerPref=" + pref
                + ", cornerRadius=" + radius;
            return radius;
        }

        private static int _lastAccentResult = -1;

        // DİKKAT: SetWindowCompositionAttribute BAŞARIDA SIFIRDAN FARKLI (BOOL TRUE)
        // döner. Önceki sürümde sıfır başarı sayıldığı için blur gerçekte
        // uygulandığı hâlde "olmadı" diye okunuyor ve pencere opak yedeğe düşüyordu.
        // GradientColor'ın alfası sıfır olursa akrilik bazı yapılarda siyah
        // boyuyor; 0x01 bırakılır, rengi kullanıcının ayarı (WPF kenarlığı) verir.
        private static bool EnableAccentBlur(IntPtr hwnd, int accentState)
        {
            try
            {
                var accent = new AccentPolicy
                {
                    AccentState = accentState,
                    GradientColor = unchecked((int)0x01000000)
                };
                int size = Marshal.SizeOf(accent);
                IntPtr ptr = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WCA_ACCENT_POLICY,
                    SizeOfData = size,
                    Data = ptr
                };
                _lastAccentResult = SetWindowCompositionAttribute(hwnd, ref data);
                Marshal.FreeHGlobal(ptr);
                return _lastAccentResult != 0;
            }
            catch { _lastAccentResult = -2; return false; }
        }

        // --- Duvar kâğıdı yolu ve düz masaüstü rengi ---
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SystemParametersInfoW(uint action, uint param,
            System.Text.StringBuilder buffer, uint winIni);

        private const uint SPI_GETDESKWALLPAPER = 0x0073;

        /// <summary>
        /// Duvar kâğıdı dosyası için sırayla denenecek adaylar.
        /// SPI_GETDESKWALLPAPER tek başına yetmiyor: Windows Spotlight,
        /// slayt gösterisi veya başka bir uygulamanın ayarladığı duvar
        /// kâğıdında boş dize ya da artık var olmayan bir yol dönebiliyor.
        /// TranscodedWallpaper ise duvar kâğıdı nereden gelirse gelsin
        /// Windows tarafından yazılıyor, bu yüzden en güvenilir ikinci adım.
        /// </summary>
        public static List<string> GetWallpaperCandidates()
        {
            var list = new List<string>();
            Action<string> add = v =>
            {
                if (string.IsNullOrEmpty(v)) return;
                try
                {
                    v = Environment.ExpandEnvironmentVariables(v.Trim());
                    if (v.Length == 0 || !File.Exists(v)) return;
                    foreach (var have in list)
                        if (string.Equals(have, v, StringComparison.OrdinalIgnoreCase)) return;
                    list.Add(v);
                }
                catch { }
            };

            // 1) Sistemin bildirdiği yol
            try
            {
                var sb = new System.Text.StringBuilder(520);
                if (SystemParametersInfoW(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
                    add(sb.ToString());
            }
            catch { }

            // 2) Kayıt defterindeki yol
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                    if (k != null) add(k.GetValue("WallPaper") as string);
            }
            catch { }

            string themes = null;
            try
            {
                themes = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Windows\Themes");
            }
            catch { }

            // 3) Windows'un yeniden kodladığı kopya (uzantısı yok; biçimi
            //    akıştan okuduğumuz için bu sorun değil)
            if (themes != null) add(Path.Combine(themes, "TranscodedWallpaper"));

            // 4) Çok ekranlı kurulumda ekran başına yazılan kopyalar
            if (themes != null) add(Path.Combine(themes, "CachedFiles", "TranscodedWallpaper"));
            if (themes != null)
            {
                try
                {
                    string cache = Path.Combine(themes, "CachedFiles");
                    if (Directory.Exists(cache))
                    {
                        var files = new List<FileInfo>();
                        foreach (var f in Directory.GetFiles(cache)) files.Add(new FileInfo(f));
                        files.Sort((x, y) => y.LastWriteTimeUtc.CompareTo(x.LastWriteTimeUtc));
                        foreach (var f in files) add(f.FullName);
                    }
                }
                catch { }
            }
            return list;
        }

        public static string GetWallpaperPath()
        {
            var c = GetWallpaperCandidates();
            return c.Count > 0 ? c[0] : null;
        }

        /// <summary>
        /// Duvar kâğıdının kimliği: yol + son yazma zamanı + boyut.
        /// Windows duvar kâğıdını TranscodedWallpaper dosyasına yeniden
        /// kodlar, yani YOL AYNI KALIR; değişimi yalnızca dosyanın kendisi
        /// ele verir. Bu yüzden karşılaştırma yola değil imzaya bakar.
        /// </summary>
        public static string GetWallpaperSignature()
        {
            // Tek yola bakmak yetmiyor: Windows kimi zaman TranscodedWallpaper
            // yerine CachedFiles altına yeni bir dosya yazıyor, Spotlight ise
            // SPI/kayıt defteri yolunu hiç doldurmuyor. Bu yüzden imza bütün
            // adayları kapsar; herhangi biri değişirse zemin yenilenir.
            try
            {
                var sb = new System.Text.StringBuilder();
                foreach (var path in GetWallpaperCandidates())
                {
                    try
                    {
                        var fi = new FileInfo(path);
                        sb.Append(path).Append('|')
                          .Append(fi.LastWriteTimeUtc.Ticks).Append('|')
                          .Append(fi.Length).Append(';');
                    }
                    catch { sb.Append(path).Append(";"); }
                }
                return sb.Length == 0 ? "(yok)" : sb.ToString();
            }
            catch { return "(hata)"; }
        }

        // --- Masaüstü katmanının z-sırası ---
        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder cls, int max);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private const uint GW_HWNDNEXT = 2;

        private static IntPtr _deskCache;
        private static DateTime _deskCacheAt;

        private static bool IsDesktopClass(string c)
        {
            return c == "WorkerW" || c == "Progman";
        }

        /// <summary>
        /// Z-sırasında en üstteki masaüstü penceresi (Progman / WorkerW).
        /// Çitleri "en alta" değil "masaüstünün hemen üstüne" koymak gerekir:
        /// Explorer masaüstüne dönüldüğünde WorkerW'yi öne aldığı için en
        /// alttaki pencereler onun ARKASINDA kalıp kayboluyordu.
        /// </summary>
        /// <summary>
        /// Z-sırasının EN ALTINDAKİ masaüstü penceresi (Progman / WorkerW).
        /// Önceden en ÜSTTEKİ alınıyordu; Windows'ta birden çok WorkerW olur
        /// ve bunlardan biri geçici olarak yükselebiliyor. Çitler o yükselmiş
        /// pencerenin üstüne iliştirilince tarayıcının önüne çıkıyorlardı.
        /// En alttakini hedeflemek, çitlerin hiçbir zaman normal pencerelerin
        /// önüne geçememesini garanti eder.
        /// </summary>
        public static IntPtr GetTopDesktopWindow()
        {
            // Sürükleme sırasında WM_WINDOWPOSCHANGING çok sık gelir;
            // pencere listesini her seferinde taramamak için kısa süre saklanır.
            if (_deskCache != IntPtr.Zero && (DateTime.UtcNow - _deskCacheAt).TotalMilliseconds < 800)
                return _deskCache;
            try
            {
                var sb = new System.Text.StringBuilder(64);
                IntPtr h = GetTopWindow(IntPtr.Zero);
                IntPtr lowest = IntPtr.Zero;
                int guard = 0;
                while (h != IntPtr.Zero && guard++ < 3000)
                {
                    sb.Length = 0;
                    GetClassName(h, sb, sb.Capacity);
                    // Üstten alta taranır; son bulunan en alttakidir.
                    if (IsDesktopClass(sb.ToString())) lowest = h;
                    h = GetWindow(h, GW_HWNDNEXT);
                }
                if (lowest != IntPtr.Zero)
                {
                    _deskCache = lowest;
                    _deskCacheAt = DateTime.UtcNow;
                    return lowest;
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        /// <summary>Kullanıcı şu an masaüstünde mi?</summary>
        public static bool IsDesktopForeground()
        {
            try
            {
                var sb = new System.Text.StringBuilder(64);
                GetClassName(GetForegroundWindow(), sb, sb.Capacity);
                return IsDesktopClass(sb.ToString());
            }
            catch { return false; }
        }

        /// <summary>Pencereyi masaüstünün hemen üstüne yerleştirir.</summary>
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowW(string cls, string title);
        [DllImport("user32.dll")]
        private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);
        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg,
            IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        public static string PinDiagnostics = "(denenmedi)";

        /// <summary>
        /// Duvar kâğıdını çizen masaüstü penceresi (Progman). 0x052C iletisi
        /// Explorer'a WorkerW katmanını oluşturtur; bu yapılmadan Progman
        /// kimi Windows sürümlerinde çocuk pencere kabul etmiyor.
        /// </summary>
        public static IntPtr GetDesktopHost()
        {
            try
            {
                IntPtr progman = FindWindowW("Progman", null);
                if (progman == IntPtr.Zero) return IntPtr.Zero;
                IntPtr unused;
                SendMessageTimeoutW(progman, 0x052C, IntPtr.Zero, IntPtr.Zero,
                    0x0002 /* SMTO_ABORTIFHUNG */, 1000, out unused);
                return progman;
            }
            catch { return IntPtr.Zero; }
        }

        /// <summary>
        /// Pencereyi masaüstünün çocuğu yapar. Böylece çit masaüstünün bir
        /// parçası olur: "Masaüstünü göster" onu gizleyemez ve hiçbir normal
        /// pencerenin önüne geçemez. true dönerse sabitlendi.
        /// </summary>
        public static bool PinToDesktop(IntPtr hwnd)
        {
            try
            {
                IntPtr host = GetDesktopHost();
                if (host == IntPtr.Zero) { PinDiagnostics = "Progman bulunamadı"; return false; }
                if (GetParent(hwnd) == host) { PinDiagnostics = "zaten sabit"; return true; }
                IntPtr prev = SetParent(hwnd, host);
                bool ok = GetParent(hwnd) == host;
                PinDiagnostics = ok ? "sabit (Progman)" : "SetParent başarısız";
                return ok;
            }
            catch (Exception ex) { PinDiagnostics = "hata: " + ex.GetType().Name; return false; }
        }

        public static void UnpinFromDesktop(IntPtr hwnd)
        {
            try
            {
                if (GetParent(hwnd) == IntPtr.Zero) return;
                SetParent(hwnd, IntPtr.Zero);
                PinDiagnostics = "serbest";
            }
            catch { }
        }

        public static bool IsPinnedToDesktop(IntPtr hwnd)
        {
            try { return GetParent(hwnd) != IntPtr.Zero; }
            catch { return false; }
        }

        /// <summary>Sabitlenmiş çiti masaüstü simgelerinin üstüne alır.</summary>
        public static void BringToTopWithinParent(IntPtr hwnd)
        {
            try
            {
                SetWindowPos(hwnd, IntPtr.Zero /* HWND_TOP */, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        public static void PlaceAboveDesktop(IntPtr hwnd)
        {
            try
            {
                IntPtr desk = GetTopDesktopWindow();
                if (desk == IntPtr.Zero || desk == hwnd) return;
                SetWindowPos(hwnd, desk, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        /// <summary>Duvar kâğıdı yoksa masaüstünün düz rengi.</summary>
        public static Color GetDesktopColor()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors"))
                {
                    var v = k == null ? null : k.GetValue("Background") as string;
                    if (!string.IsNullOrEmpty(v))
                    {
                        var p = v.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length == 3)
                            return Color.FromRgb(byte.Parse(p[0]), byte.Parse(p[1]), byte.Parse(p[2]));
                    }
                }
            }
            catch { }
            return Color.FromRgb(0x10, 0x14, 0x1C);
        }

        // --- Kabuğu uyar: taşınan öğe masaüstünden hemen kalksın ---
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        private const int SHCNE_UPDATEDIR = 0x00001000;
        private const uint SHCNF_PATHW = 0x0005;
        private const uint SHCNF_FLUSH = 0x1000;

        public static void RefreshFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return;
            IntPtr p = IntPtr.Zero;
            try
            {
                p = Marshal.StringToHGlobalUni(folder);
                SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW | SHCNF_FLUSH, p, IntPtr.Zero);
            }
            catch { }
            finally { if (p != IntPtr.Zero) Marshal.FreeHGlobal(p); }
        }

        // --- Gerçek sistem ikonu (dosya + klasör) ---
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            ref SHFILEINFO psfi, uint cbSizeFileInfo, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        // Bitmap.GetHicon gibi dışarıdan gelen handle'ları serbest bırakmak için
        public static void DestroyIconHandle(IntPtr hIcon)
        {
            try { if (hIcon != IntPtr.Zero) DestroyIcon(hIcon); } catch { }
        }

        private const uint SHGFI_ICON = 0x000000100;
        private const uint SHGFI_LARGEICON = 0x000000000;
        private const uint SHGFI_SYSICONINDEX = 0x000004000;
        private const int ILD_TRANSPARENT = 0x00000001;
        private static Guid IID_IImageList = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");

        // Sistem görüntü listesinden büyük/jumbo ikon (IImageList). GetIcon 8. metod.
        [DllImport("shell32.dll", EntryPoint = "#727")]
        private static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

        [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IImageList
        {
            [PreserveSig] int Add_();
            [PreserveSig] int ReplaceIcon_();
            [PreserveSig] int SetOverlayImage_();
            [PreserveSig] int Replace_();
            [PreserveSig] int AddMasked_();
            [PreserveSig] int Draw_();
            [PreserveSig] int Remove_();
            [PreserveSig] int GetIcon(int i, int flags, ref IntPtr picon);
            // (kalan metodlar gerekli değil)
        }

        // Küçük (32px) klasik yöntem — jumbo başarısız olursa yedek
        public static ImageSource GetIconSource(string path)
        {
            try
            {
                var info = new SHFILEINFO();
                SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info),
                    SHGFI_ICON | SHGFI_LARGEICON);
                if (info.hIcon == IntPtr.Zero) return null;
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                DestroyIcon(info.hIcon);
                src.Freeze();
                return src;
            }
            catch { return null; }
        }

        // İkon önbelleği: her yenilemede kabuk (shell) ikonunu yeniden çıkarmak
        // pahalıdır; ayar penceresindeki her hareket yeniden yükleme tetikliyordu.
        private static readonly Dictionary<string, ImageSource> _iconCache =
            new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private const int IconCacheLimit = 500;

        public static void ClearIconCache()
        {
            lock (_iconCache) _iconCache.Clear();
        }

        // İstenen boyuta göre yüksek kaliteli ikon (önbellekli)
        public static ImageSource GetIconSource(string path, int size)
        {
            string key = null;
            try
            {
                long stamp = 0;
                try { if (File.Exists(path)) stamp = File.GetLastWriteTimeUtc(path).Ticks; }
                catch { }
                key = path + "|" + size + "|" + stamp;
                lock (_iconCache)
                {
                    ImageSource hit;
                    if (_iconCache.TryGetValue(key, out hit)) return hit;
                }
            }
            catch { key = null; }

            var loaded = LoadIconSource(path, size);
            if (loaded != null && key != null)
            {
                lock (_iconCache)
                {
                    if (_iconCache.Count >= IconCacheLimit) _iconCache.Clear();
                    _iconCache[key] = loaded;
                }
            }
            return loaded;
        }

        private static ImageSource LoadIconSource(string path, int size)
        {
            try
            {
                // 0=SHIL_LARGE(32) 1=SMALL(16) 2=EXTRALARGE(48) 4=JUMBO(256)
                int shil = size <= 16 ? 1 : size <= 32 ? 0 : size <= 48 ? 2 : 4;

                var shfi = new SHFILEINFO();
                IntPtr r = SHGetFileInfo(path, 0, ref shfi,
                    (uint)Marshal.SizeOf(shfi), SHGFI_SYSICONINDEX);
                if (r == IntPtr.Zero) return GetIconSource(path);

                IImageList iml;
                if (SHGetImageList(shil, ref IID_IImageList, out iml) != 0 || iml == null)
                    return GetIconSource(path);

                IntPtr hicon = IntPtr.Zero;
                if (iml.GetIcon(shfi.iIcon, ILD_TRANSPARENT, ref hicon) != 0 || hicon == IntPtr.Zero)
                    return GetIconSource(path);

                var src = Imaging.CreateBitmapSourceFromHIcon(
                    hicon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                DestroyIcon(hicon);
                src.Freeze();
                return src;
            }
            catch { return GetIconSource(path); }
        }

        // ---- Klasör seçme penceresi (SHBrowseForFolder) ----
        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SHBrowseForFolder(ref BROWSEINFO lpbi);
        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern bool SHGetPathFromIDList(IntPtr pidl, System.Text.StringBuilder pszPath);
        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr pv);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct BROWSEINFO
        {
            public IntPtr hwndOwner;
            public IntPtr pidlRoot;
            public string pszDisplayName;
            public string lpszTitle;
            public uint ulFlags;
            public IntPtr lpfn;
            public IntPtr lParam;
            public int iImage;
        }

        public static string PickFolder(string title)
        {
            try
            {
                var bi = new BROWSEINFO
                {
                    lpszTitle = title,
                    // RETURNONLYFSDIRS | NEWDIALOGSTYLE | EDITBOX
                    ulFlags = 0x00000001 | 0x00000040 | 0x00000010,
                    pszDisplayName = new string('\0', 260)
                };
                IntPtr pidl = SHBrowseForFolder(ref bi);
                if (pidl == IntPtr.Zero) return null;
                try
                {
                    var sb = new System.Text.StringBuilder(260);
                    return SHGetPathFromIDList(pidl, sb) ? sb.ToString() : null;
                }
                finally { CoTaskMemFree(pidl); }
            }
            catch { return null; }
        }
    }

    // =====================================================================
    //  DİYALOG KABUĞU — çit pencereleriyle aynı cam kurulumu
    // =====================================================================
    internal static class DialogChrome
    {
        /// <summary>
        /// Diyaloğu sistem çerçevesinden çıkarıp koyu cam bir kabuğa alır.
        /// Ana penceredeki çalışan yolu kullanır: katmanlı pencere
        /// (AllowsTransparency="True") DWM blur'ü engellediği için KAPALI kalır.
        /// </summary>
        public static void Apply(Window w, string title, UIElement content)
        {
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = false;
            w.Background = Brushes.Transparent;
            w.ResizeMode = ResizeMode.NoResize;
            w.ShowInTaskbar = false;

            // Koyu denetim stilleri yalnızca bu pencereye bağlanır: anahtarsız
            // oldukları için uygulama çapında birleştirilselerdi çitlerin
            // içindeki denetimleri de ele geçirirlerdi.
            try
            {
                w.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/ModernFences;component/DialogDark.xaml", UriKind.Relative)
                });
            }
            catch (Exception ex) { App.LogError(ex); }

            var root = new Border();
            var bs = Application.Current.TryFindResource("FenceDialogBorderStyle") as Style;
            if (bs != null) root.Style = bs;

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new Grid { Height = 42, Background = Brushes.Transparent };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Left) { try { w.DragMove(); } catch { } }
            };

            var caption = new TextBlock { Text = title };
            var ts = w.TryFindResource("DlgTitleStyle") as Style;
            if (ts != null) caption.Style = ts;
            else { caption.Foreground = Brushes.White; caption.Margin = new Thickness(14, 0, 8, 0); }
            Grid.SetColumn(caption, 0);
            header.Children.Add(caption);

            var closeBtn = new Button
            {
                Content = "✕",
                Width = 30,
                Height = 26,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0),
                ToolTip = "Kapat"
            };
            var cs = Application.Current.TryFindResource("FenceCloseButtonStyle") as Style;
            if (cs != null) closeBtn.Style = cs;
            closeBtn.Click += (s, e) => w.Close();
            Grid.SetColumn(closeBtn, 1);
            header.Children.Add(closeBtn);

            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            Grid.SetRow(content, 1);
            grid.Children.Add(content);

            // Cam tonu: bulanık duvar kâğıdının üstüne biner.
            var tint = new Border { IsHitTestVisible = false };
            var tb2 = Application.Current.TryFindResource("DialogGlassBackgroundBrush") as Brush;
            tint.Background = tb2 ?? new SolidColorBrush(Color.FromArgb(0xD9, 0x12, 0x16, 0x1E));
            Grid.SetRowSpan(tint, 2);
            grid.Children.Insert(0, tint);

            var topGlow = new Border
            {
                Height = 2,
                Margin = new Thickness(24, 0, 24, 0),
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(1),
                IsHitTestVisible = false,
                Background = Application.Current.TryFindResource("TopEdgeGlowBrush") as Brush
            };
            Grid.SetRowSpan(topGlow, 2);
            grid.Children.Add(topGlow);

            root.Child = grid;
            w.Content = root;

            // Sistem kapatma düğmesi yok: Esc her zaman kapatabilsin.
            w.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) w.Close(); };

            w.SourceInitialized += (s, e) =>
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(w).Handle;
                    bool glass;
                    int radius = Native.ApplyGlass(hwnd, 12, out glass);
                    root.CornerRadius = new CornerRadius(radius);

                    var src = HwndSource.FromHwnd(hwnd);
                    if (src != null && src.CompositionTarget != null)
                        src.CompositionTarget.BackgroundColor = Colors.Black;

                    // Zemin: çitlerle aynı bulanık duvar kâğıdı.
                    var img = App.BlurredWallpaper;
                    if (img == null)
                    {
                        root.Background = new SolidColorBrush(Color.FromRgb(0x12, 0x16, 0x1E));
                        return;
                    }
                    double k = App.WallScale;
                    root.Background = new ImageBrush(img)
                    {
                        Stretch = Stretch.Fill,
                        ViewboxUnits = BrushMappingMode.Absolute,
                        ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                        Viewport = new Rect(0, 0, 1, 1),
                        Viewbox = new Rect((w.Left - App.WallLeft) * k, (w.Top - App.WallTop) * k,
                                           Math.Max(1, w.Width * k), Math.Max(1, w.Height * k))
                    };
                }
                catch (Exception ex) { App.LogError(ex); }
            };
        }
    }

    // =====================================================================
    //  BASİT METİN GİRİŞ DİYALOĞU
    // =====================================================================
    internal static class PromptDialog
    {
        public static string Show(string prompt, string title, string def)
        {
            var w = new Window
            {
                Title = title,
                Width = 360,
                Height = 170,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow
            };

            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8) });
            var tb = new TextBox { Text = def ?? "" };
            panel.Children.Add(tb);

            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            var ok = new Button { Content = "Tamam", Width = 75, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var cancel = new Button { Content = "İptal", Width = 75, IsCancel = true };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            panel.Children.Add(btns);
            DialogChrome.Apply(w, w.Title, panel);

            string result = null;
            ok.Click += (s, e) => { result = tb.Text; w.DialogResult = true; };
            w.Loaded += (s, e) => { tb.SelectAll(); tb.Focus(); };

            return w.ShowDialog() == true ? result : null;
        }
    }

    // =====================================================================
    //  PENCERE AYARLARI (renk / şeffaflık / boyut / fare ile aç-kapat)
    // =====================================================================
    internal static class SettingsDialog
    {
        private static readonly (string Name, byte R, byte G, byte B)[] Presets =
        {
            ("Koyu Füme", 18, 22, 30),
            ("Gece Mavisi", 14, 34, 68),
            ("Zümrüt Cam", 12, 52, 50),
            ("Mor Cam", 46, 22, 74),
            ("Saf Siyah", 0, 0, 0),
            ("Açık Buz", 215, 228, 245)
        };

        public static void Show(Window owner, FenceData d, Action apply)
        {
            var w = new Window
            {
                Title = "Modern Fences — Ayarlar",
                Width = 640,
                Height = 520,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                Topmost = true,
                Owner = owner
            };

            // Ana 2 sütunlu düzen: Sol kategori menüsü + Sağ içerik alanı
            var rootGrid = new Grid { Margin = new Thickness(12, 4, 12, 12) };
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154) });
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // --- SOL KENAR ÇUBUĞU ---
            var sideBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0x06, 0x08, 0x0E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 12, 0)
            };
            var sideStack = new StackPanel();
            sideStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(d.Title) ? "Çit Ayarları" : d.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(8, 4, 8, 10),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var navAppearance = MakeNav("Görünüm", "M 2,10 L 8,4 L 12,8 L 6,14 L 2,14 Z", true);
            var navLayout = MakeNav("Boyut & Sıra", "M 2,2 L 6,2 L 6,6 L 2,6 Z M 9,2 L 13,2 L 13,6 L 9,6 Z M 2,9 L 6,9 L 6,13 L 2,13 Z M 9,9 L 13,9 L 13,13 L 9,13 Z", false);
            var navBehavior = MakeNav("Davranış", "M 2,4 L 13,4 M 2,10 L 13,10 M 5,2 L 5,6 M 10,8 L 10,12", false);
            sideStack.Children.Add(navAppearance);
            sideStack.Children.Add(navLayout);
            sideStack.Children.Add(navBehavior);
            sideBorder.Child = sideStack;
            Grid.SetColumn(sideBorder, 0);
            Grid.SetRowSpan(sideBorder, 2);
            rootGrid.Children.Add(sideBorder);

            // --- SAĞ İÇERİK PANELLERİ ---
            var pageAppearance = new StackPanel();
            var pageLayout = new StackPanel { Visibility = Visibility.Collapsed };
            var pageBehavior = new StackPanel { Visibility = Visibility.Collapsed };

            // === SEKME 1: GÖRÜNÜM ===
            // Canlı Önizleme Kartı
            var previewCard = MakeCard("Canlı Önizleme");
            var previewStage = new Border
            {
                Height = 112,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1)
            };
            if (App.BlurredWallpaper != null)
                previewStage.Background = new ImageBrush(App.BlurredWallpaper) { Stretch = Stretch.UniformToFill };
            else
                previewStage.Background = new LinearGradientBrush(
                    Color.FromRgb(0x0F, 0x17, 0x2A), Color.FromRgb(0x1E, 0x29, 0x3B), 45);

            var miniFence = new Border
            {
                Width = 270,
                Height = 86,
                CornerRadius = new CornerRadius(Math.Min(16, d.Corner)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var miniGrid = new Grid();
            miniGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
            miniGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var miniTint = new Border { IsHitTestVisible = false };
            Grid.SetRowSpan(miniTint, 2);
            miniGrid.Children.Add(miniTint);

            var miniGlow = new Border
            {
                Height = 2,
                Margin = new Thickness(18, 0, 18, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Background = Application.Current.TryFindResource("TopEdgeGlowBrush") as Brush
            };
            Grid.SetRowSpan(miniGlow, 2);
            miniGrid.Children.Add(miniGlow);

            var miniTitle = new TextBlock
            {
                Text = string.IsNullOrEmpty(d.Title) ? "Masaüstü Çiti" : d.Title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 10, 0)
            };
            Grid.SetRow(miniTitle, 0);
            miniGrid.Children.Add(miniTitle);

            var miniIcons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var miniIconVisuals = new List<Border>();
            Color[] sampleColors =
            {
                Color.FromRgb(0x38, 0xBD, 0xF8),
                Color.FromRgb(0xFB, 0xBF, 0x24),
                Color.FromRgb(0x34, 0xD3, 0x99),
                Color.FromRgb(0xA7, 0x8B, 0xFA)
            };
            string[] sampleNames = { "Projeler", "Belgeler", "Medya", "Notlar" };
            for (int i = 0; i < 4; i++)
            {
                var col = new StackPanel { Width = 58, HorizontalAlignment = HorizontalAlignment.Center };
                var ic = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(sampleColors[i]),
                    Tag = sampleColors[i],
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                miniIconVisuals.Add(ic);
                col.Children.Add(ic);
                col.Children.Add(new TextBlock
                {
                    Text = sampleNames[i],
                    FontSize = 9.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0)
                });
                miniIcons.Children.Add(col);
            }
            Grid.SetRow(miniIcons, 1);
            miniGrid.Children.Add(miniIcons);
            miniFence.Child = miniGrid;
            previewStage.Child = miniFence;
            ((StackPanel)previewCard.Child).Children.Add(previewStage);

            // Cam zemininin durumu her zaman yazılır: ekranı göremediğimiz
            // için tek bir ayar ekranı görüntüsü sorunu anlatabilsin.
            bool glassReady = App.BlurredWallpaper != null;
            ((StackPanel)previewCard.Child).Children.Add(new TextBlock
            {
                Text = (glassReady ? "Cam zemini hazır — " : "Cam zemini KURULAMADI — ")
                       + App.WallDiagnostics,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 8, 2, 0),
                Foreground = new SolidColorBrush(glassReady
                    ? Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF)
                    : Color.FromRgb(0xFB, 0xBF, 0x24))
            });
            pageAppearance.Children.Add(previewCard);

            // Renk Paleti & Cam Tonu Kartı
            var colorCard = MakeCard("Renk Paleti & Cam Tonu");
            var colorStack = (StackPanel)colorCard.Child;

            var rs = MakeSlider(0, 255, d.R);
            var gs = MakeSlider(0, 255, d.G);
            var bs = MakeSlider(0, 255, d.B);
            var a = MakeSlider(0, 255, d.A);

            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 8) };
            foreach (var p in Presets)
            {
                var preset = p;
                var sw = new Button
                {
                    Width = 28,
                    Height = 28,
                    MinHeight = 28,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 8, 0),
                    ToolTip = preset.Name,
                    Background = new SolidColorBrush(Color.FromRgb(preset.R, preset.G, preset.B))
                };
                sw.Click += (s, e) =>
                {
                    rs.Value = preset.R;
                    gs.Value = preset.G;
                    bs.Value = preset.B;
                };
                presetRow.Children.Add(sw);
            }
            colorStack.Children.Add(presetRow);

            TextBlock aVal, rVal, gVal, bVal;
            colorStack.Children.Add(Row("Cam tonu (sol: berrak)", a, out aVal));
            colorStack.Children.Add(Row("Kırmızı (R)", rs, out rVal));
            colorStack.Children.Add(Row("Yeşil (G)", gs, out gVal));
            colorStack.Children.Add(Row("Mavi (B)", bs, out bVal));
            pageAppearance.Children.Add(colorCard);

            // Simge Rengi Kartı
            var tintCard = MakeCard("Simge Görünümü (Tint / Chameleon)");
            var tintStack = (StackPanel)tintCard.Child;
            var tintChk = new CheckBox
            {
                Content = "Simgeleri tek renk (beyaz siluet) yap",
                IsChecked = d.IconTint,
                Margin = new Thickness(0, 2, 0, 8)
            };
            var fade = MakeSlider(10, 100, d.IconFade);
            TextBlock fadeVal;
            tintStack.Children.Add(tintChk);
            tintStack.Children.Add(Row("Simge opaklığı", fade, out fadeVal));
            pageAppearance.Children.Add(tintCard);

            // === SEKME 2: BOYUT & SIRA ===
            var sizeCard = MakeCard("Boyut & Köşe Yuvarlaklığı");
            var sizeStack = (StackPanel)sizeCard.Child;
            var ws = MakeSlider(180, 1600, d.Width);
            var hs = MakeSlider(120, 2000, d.Height);
            var ico = MakeSlider(16, 64, d.IconSize);
            var cor = MakeSlider(0, 24, d.Corner);
            // Köşeleri DWM yuvarlıyor ve yalnızca üç kademe sunuyor
            // (köşeli / az / çok), piksel cinsinden serbest yarıçap yok.
            cor.ToolTip = "0 = köşeli · 1-6 = az yuvarlak · 7+ = çok yuvarlak"
                        + "\n(Windows köşeleri üç kademede çiziyor)";
            TextBlock wVal, hVal, icoVal, corVal;
            sizeStack.Children.Add(Row("Genişlik", ws, out wVal));
            sizeStack.Children.Add(Row("Yükseklik", hs, out hVal));
            sizeStack.Children.Add(Row("Simge boyutu", ico, out icoVal));
            sizeStack.Children.Add(Row("Köşe yuvarlaklığı", cor, out corVal));
            pageLayout.Children.Add(sizeCard);

            var viewCard = MakeCard("Düzen & Sıralama");
            var viewStack = (StackPanel)viewCard.Child;
            var listChk = new CheckBox
            {
                Content = "Kompakt liste görünümü (boyut ve tarih ile)",
                IsChecked = d.ListView,
                Margin = new Thickness(0, 2, 0, 10)
            };
            viewStack.Children.Add(listChk);
            viewStack.Children.Add(new TextBlock
            {
                Text = "Sıralama yöntemi",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            var sortCombo = new ComboBox();
            sortCombo.Items.Add("Ada göre sırala");
            sortCombo.Items.Add("Türe göre sırala");
            sortCombo.Items.Add("Elle sırala (sürükle)");
            sortCombo.SelectedIndex = (d.Sort >= 0 && d.Sort <= 2) ? d.Sort : 0;
            viewStack.Children.Add(sortCombo);
            pageLayout.Children.Add(viewCard);

            // === SEKME 3: DAVRANIŞ ===
            var behCard = MakeCard("Etkileşim & Koruma");
            var behStack = (StackPanel)behCard.Child;
            var lockChk = new CheckBox
            {
                Content = "Çiti kilitle (taşıma ve boyutlandırma kapalı)",
                IsChecked = d.Locked,
                Margin = new Thickness(0, 4, 0, 12)
            };
            var chk = new CheckBox
            {
                Content = "Fare üzerine gelince aç, çekilince kapat (Auto-Hide)",
                IsChecked = d.AutoHide,
                Margin = new Thickness(0, 0, 0, 4)
            };
            behStack.Children.Add(lockChk);
            behStack.Children.Add(chk);
            pageBehavior.Children.Add(behCard);

            var hintCard = MakeCard("Kısayollar");
            var hintStack = (StackPanel)hintCard.Child;
            hintStack.Children.Add(new TextBlock
            {
                Text = "Ctrl + Alt + Space  →  Tüm çitlerde hızlı arama\n"
                     + "Ctrl + Alt + F  →  Çitleri 3 saniye öne getir (Peek)\n"
                     + "Ctrl + Alt + H  →  Tüm çitleri gizle / göster",
                FontSize = 12,
                LineHeight = 20,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF))
            });
            pageBehavior.Children.Add(hintCard);

            // Sekme geçişleri
            navAppearance.Checked += (s, e) =>
            {
                pageAppearance.Visibility = Visibility.Visible;
                pageLayout.Visibility = Visibility.Collapsed;
                pageBehavior.Visibility = Visibility.Collapsed;
            };
            navLayout.Checked += (s, e) =>
            {
                pageAppearance.Visibility = Visibility.Collapsed;
                pageLayout.Visibility = Visibility.Visible;
                pageBehavior.Visibility = Visibility.Collapsed;
            };
            navBehavior.Checked += (s, e) =>
            {
                pageAppearance.Visibility = Visibility.Collapsed;
                pageLayout.Visibility = Visibility.Collapsed;
                pageBehavior.Visibility = Visibility.Visible;
            };

            var rightContainer = new StackPanel();
            rightContainer.Children.Add(pageAppearance);
            rightContainer.Children.Add(pageLayout);
            rightContainer.Children.Add(pageBehavior);

            var scroll = new ScrollViewer { Content = rightContainer, Padding = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(scroll, 1);
            Grid.SetRow(scroll, 0);
            rootGrid.Children.Add(scroll);

            // Alt kapatma butonu
            var close = new Button
            {
                Content = "Tamam",
                Width = 96,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 6, 0),
                IsCancel = true
            };
            Grid.SetColumn(close, 1);
            Grid.SetRow(close, 1);
            rootGrid.Children.Add(close);

            // Canlı güncelleme (mevcut mantık aynen korunur)
            Action update = () =>
            {
                d.R = (int)rs.Value; d.G = (int)gs.Value; d.B = (int)bs.Value;
                d.A = (int)a.Value; d.Width = (int)ws.Value; d.Height = (int)hs.Value;
                d.IconSize = (int)ico.Value; d.Corner = (int)cor.Value;
                d.Sort = sortCombo.SelectedIndex < 0 ? 0 : sortCombo.SelectedIndex;
                d.Locked = lockChk.IsChecked == true;
                d.AutoHide = chk.IsChecked == true;
                d.IconTint = tintChk.IsChecked == true;
                d.IconFade = (int)fade.Value;
                d.ListView = listChk.IsChecked == true;

                // Değer rozetlerini güncelle
                aVal.Text = (int)Math.Round(d.A * 100.0 / 255.0) + "%";
                rVal.Text = d.R.ToString();
                gVal.Text = d.G.ToString();
                bVal.Text = d.B.ToString();
                fadeVal.Text = d.IconFade + "%";
                wVal.Text = d.Width + " px";
                hVal.Text = d.Height + " px";
                icoVal.Text = d.IconSize + " px";
                corVal.Text = d.Corner + " px";

                // Canlı önizleme çitini güncelle
                miniTint.Background = new SolidColorBrush(
                    Color.FromArgb((byte)d.A, (byte)d.R, (byte)d.G, (byte)d.B));
                miniFence.CornerRadius = new CornerRadius(Math.Min(16, d.Corner));
                double icScale = 16 + ((d.IconSize - 16) / 48.0) * 14;
                double icOp = Math.Max(0.1, d.IconFade / 100.0);
                foreach (var ic in miniIconVisuals)
                {
                    ic.Width = icScale;
                    ic.Height = icScale;
                    ic.Opacity = icOp;
                    ic.Background = d.IconTint
                        ? Brushes.White
                        : new SolidColorBrush((Color)ic.Tag);
                }

                apply();
            };

            RoutedPropertyChangedEventHandler<double> onChange = (s, e) => update();
            rs.ValueChanged += onChange; gs.ValueChanged += onChange; bs.ValueChanged += onChange;
            a.ValueChanged += onChange; ws.ValueChanged += onChange; hs.ValueChanged += onChange;
            ico.ValueChanged += onChange; cor.ValueChanged += onChange;
            fade.ValueChanged += onChange;
            sortCombo.SelectionChanged += (s, e) => update();
            lockChk.Checked += (s, e) => update();
            lockChk.Unchecked += (s, e) => update();
            chk.Checked += (s, e) => update();
            chk.Unchecked += (s, e) => update();
            tintChk.Checked += (s, e) => update();
            tintChk.Unchecked += (s, e) => update();
            listChk.Checked += (s, e) => update();
            listChk.Unchecked += (s, e) => update();

            DialogChrome.Apply(w, w.Title, rootGrid);
            // DialogDark yüklendikten sonra stilleri bağla
            var navStyle = w.TryFindResource("DlgNavRadioStyle") as Style;
            if (navStyle != null)
            {
                navAppearance.Style = navStyle;
                navLayout.Style = navStyle;
                navBehavior.Style = navStyle;
            }
            var cardStyle = w.TryFindResource("DlgCardStyle") as Style;
            if (cardStyle != null)
            {
                previewCard.Style = cardStyle;
                colorCard.Style = cardStyle;
                tintCard.Style = cardStyle;
                sizeCard.Style = cardStyle;
                viewCard.Style = cardStyle;
                behCard.Style = cardStyle;
                hintCard.Style = cardStyle;
            }
            var priStyle = w.TryFindResource("DlgPrimaryButtonStyle") as Style;
            if (priStyle != null) close.Style = priStyle;

            update();
            w.ShowDialog();
        }

        private static RadioButton MakeNav(string text, string pathData, bool isChecked)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                Stroke = Brushes.White,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            sp.Children.Add(icon);
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return new RadioButton { GroupName = "SettingsNav", Content = sp, IsChecked = isChecked };
        }

        private static Border MakeCard(string title)
        {
            var st = new StackPanel();
            st.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            });
            return new Border { Child = st };
        }

        private static Slider MakeSlider(double min, double max, double val) => new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = Math.Max(min, Math.Min(max, val)),
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center
        };

        private static UIElement Row(string label, Slider s, out TextBlock valueText)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });

            var l = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = label
            };
            valueText = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var pill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = valueText
            };

            Grid.SetColumn(l, 0);
            Grid.SetColumn(s, 1);
            Grid.SetColumn(pill, 2);
            g.Children.Add(l);
            g.Children.Add(s);
            g.Children.Add(pill);
            return g;
        }
    }

    // =====================================================================
    //  OTOMATİK KURALLAR DİYALOĞU
    // =====================================================================
    internal static class RulesDialog
    {
        public static void Show(Window owner, App app)
        {
            var w = new Window
            {
                Title = "Otomatik Kurallar",
                Width = 430,
                Height = 490,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                Topmost = true,
                Owner = owner
            };

            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock
            {
                Text = "Masaüstüne YENİ düşen dosyalar, uzantısına göre seçtiğin çite otomatik taşınır.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var list = new ListBox { Height = 170 };
            panel.Children.Add(list);

            Func<string, string> titleOf = id =>
            {
                foreach (var f in app.Config.Fences) if (f.Id == id) return f.Title;
                return "(silinmiş çit)";
            };
            Action refresh = () =>
            {
                list.Items.Clear();
                foreach (var r in app.Config.Rules)
                {
                    string crit = r.Ext;
                    if (!string.IsNullOrEmpty(r.Pattern))
                        crit = (string.IsNullOrEmpty(crit) ? "" : crit + " ") + r.Pattern;
                    list.Items.Add(crit + "  →  " + titleOf(r.TargetId));
                }
            };
            refresh();

            var remove = new Button
            {
                Content = "Seçili kuralı sil",
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 150
            };
            remove.Click += (s, e) =>
            {
                int i = list.SelectedIndex;
                if (i >= 0 && i < app.Config.Rules.Count)
                {
                    app.RemoveRuleAt(i);
                    refresh();
                }
            };
            panel.Children.Add(remove);

            panel.Children.Add(new TextBlock
            {
                Text = "Yeni kural:",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 14, 0, 4)
            });

            var addRow = new StackPanel { Orientation = Orientation.Horizontal };
            var extBox = new TextBox { Width = 70, Text = ".png", ToolTip = "Uzantı (örn .png) — boş bırakılabilir", VerticalAlignment = VerticalAlignment.Center };
            var patBox = new TextBox { Width = 90, Text = "", ToolTip = "Ad kalıbı (örn ekran*) — boş bırakılabilir", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var fenceCombo = new ComboBox { Width = 150, Margin = new Thickness(6, 0, 0, 0) };
            foreach (var f in app.Config.Fences)
                if (string.IsNullOrEmpty(f.PortalPath))
                    fenceCombo.Items.Add(new ComboBoxItem { Content = f.Title, Tag = f.Id });
            if (fenceCombo.Items.Count > 0) fenceCombo.SelectedIndex = 0;

            var add = new Button { Content = "Ekle", Width = 60, Margin = new Thickness(6, 0, 0, 0) };
            add.Click += (s, e) =>
            {
                string ext = extBox.Text.Trim();
                string pat = patBox.Text.Trim();
                if (string.IsNullOrEmpty(ext) && string.IsNullOrEmpty(pat)) return;
                if (!string.IsNullOrEmpty(ext) && !ext.StartsWith(".")) ext = "." + ext;
                var item = fenceCombo.SelectedItem as ComboBoxItem;
                if (item == null)
                {
                    MessageBox.Show(
                        "Kuralın taşıyacağı bir hedef çit yok.\n\n" +
                        "Önce normal (portal olmayan) bir pencere oluşturun.",
                        "Otomatik Kurallar");
                    return;
                }
                app.AddRule(new RuleData { Ext = ext, Pattern = pat, TargetId = (string)item.Tag });
                refresh();
            };
            addRow.Children.Add(extBox);
            addRow.Children.Add(patBox);
            addRow.Children.Add(fenceCombo);
            addRow.Children.Add(add);
            panel.Children.Add(addRow);

            var applyNow = new Button
            {
                Content = "Masaüstündeki mevcut dosyaları şimdi düzenle",
                Margin = new Thickness(0, 14, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            applyNow.Click += (s, e) =>
            {
                int n = app.OrganizeExistingDesktop();
                MessageBox.Show(n + " dosya taşındı.", "Otomatik Kurallar");
            };
            panel.Children.Add(applyNow);

            var close = new Button
            {
                Content = "Kapat",
                Width = 80,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
                IsCancel = true
            };
            panel.Children.Add(close);

            DialogChrome.Apply(w, w.Title, panel);
            w.ShowDialog();
        }
    }

    // =====================================================================
    //  ANLIK GÖRÜNTÜ (SNAPSHOT) DİYALOĞU
    // =====================================================================
    internal static class SnapshotDialog
    {
        public static void Show(App app)
        {
            var w = new Window
            {
                Title = "Anlık Görüntüler",
                Width = 380,
                Height = 380,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                Topmost = true
            };
            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock
            {
                Text = "Masaüstü düzeninin fotoğrafını al; bir şey bozulursa geri yükle.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var list = new ListBox { Height = 160 };
            Action refresh = () =>
            {
                list.Items.Clear();
                foreach (var n in app.GetSnapshots()) list.Items.Add(n);
            };
            refresh();
            panel.Children.Add(list);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var nameBox = new TextBox { Width = 150, Text = "düzen1", VerticalAlignment = VerticalAlignment.Center };
            var save = new Button { Content = "Kaydet", Width = 80, Margin = new Thickness(8, 0, 0, 0) };
            save.Click += (s, e) =>
            {
                string nm = SafeName(nameBox.Text.Trim());
                if (nm.Length == 0) return;
                app.SaveSnapshot(nm);
                refresh();
            };
            row.Children.Add(nameBox);
            row.Children.Add(save);
            panel.Children.Add(row);

            var row2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var restore = new Button { Content = "Geri Yükle", Width = 100 };
            restore.Click += (s, e) =>
            {
                if (list.SelectedItem != null)
                {
                    app.RestoreSnapshot((string)list.SelectedItem);
                    w.Close();
                }
            };
            var del = new Button { Content = "Sil", Width = 70, Margin = new Thickness(8, 0, 0, 0) };
            del.Click += (s, e) =>
            {
                if (list.SelectedItem != null) { app.DeleteSnapshot((string)list.SelectedItem); refresh(); }
            };
            row2.Children.Add(restore);
            row2.Children.Add(del);
            panel.Children.Add(row2);

            var close = new Button
            {
                Content = "Kapat",
                Width = 80,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0),
                IsCancel = true
            };
            panel.Children.Add(close);

            DialogChrome.Apply(w, w.Title, panel);
            w.ShowDialog();
        }

        private static string SafeName(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }
    }

    // =====================================================================
    //  HIZLI ARAMA ÇUBUĞU (SPOTLIGHT — Ctrl + Alt + Space)
    // =====================================================================
    internal static class QuickSearchDialog
    {
        private class SearchEntry
        {
            public string Name;
            public string FullPath;
            public string FenceTitle;
        }

        private static Window _open;

        public static void Show(App app)
        {
            if (_open != null)
            {
                try { _open.Activate(); } catch { }
                return;
            }

            // Tüm çitlerdeki öğeleri topla (hem normal depolar hem portallar)
            var all = new List<SearchEntry>();
            foreach (var f in app.Config.Fences)
            {
                string dir = string.IsNullOrEmpty(f.PortalPath) ? app.StorePathFor(f) : f.PortalPath;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var d in Directory.GetDirectories(dir))
                        all.Add(new SearchEntry { Name = Path.GetFileName(d), FullPath = d, FenceTitle = f.Title });
                    foreach (var file in Directory.GetFiles(dir))
                        all.Add(new SearchEntry { Name = Path.GetFileName(file), FullPath = file, FenceTitle = f.Title });
                }
                catch { }
            }

            var w = new Window
            {
                Title = "Çitlerde Ara",
                Width = 520,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 460,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = false,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            w.Left = Math.Max(20, (SystemParameters.PrimaryScreenWidth - w.Width) / 2);
            w.Top = Math.Max(60, SystemParameters.PrimaryScreenHeight * 0.22);

            try
            {
                w.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/ModernFences;component/DialogDark.xaml", UriKind.Relative)
                });
            }
            catch { }

            var root = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xB3, 0x38, 0xBD, 0xF8)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(12),
                ClipToBounds = true,
                SnapsToDevicePixels = true
            };

            var outer = new Grid();
            var tint = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x0F, 0x13, 0x1C)),
                IsHitTestVisible = false
            };
            outer.Children.Add(tint);

            var topGlow = new Border
            {
                Height = 2,
                Margin = new Thickness(24, 0, 24, 0),
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Background = Application.Current.TryFindResource("PeekTopEdgeBrush") as Brush
            };
            outer.Children.Add(topGlow);

            var body = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };

            // Arama giriş satırı
            var searchBar = new Grid { Height = 36 };
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var mag = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,1.5 A 4.5,4.5 0 1 0 6.01,1.5 Z M 9.5,9.5 L 13,13"),
                Width = 15,
                Height = 15,
                Stretch = Stretch.Uniform,
                Stroke = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(mag, 0);
            searchBar.Children.Add(mag);

            var inputGrid = new Grid();
            var placeholder = new TextBlock
            {
                Text = "Çitlerde ara...",
                Foreground = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
                FontSize = 14.5,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Margin = new Thickness(2, 0, 0, 0)
            };
            var queryBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Brushes.White,
                CaretBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
                FontSize = 14.5,
                Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            inputGrid.Children.Add(placeholder);
            inputGrid.Children.Add(queryBox);
            Grid.SetColumn(inputGrid, 1);
            searchBar.Children.Add(inputGrid);

            var shortcutPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "ESC",
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF))
                }
            };
            Grid.SetColumn(shortcutPill, 2);
            searchBar.Children.Add(shortcutPill);
            body.Children.Add(searchBar);

            var divider = new Border
            {
                Height = 1,
                Margin = new Thickness(0, 8, 0, 6),
                Background = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(divider);

            var resultsList = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                MaxHeight = 320,
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(resultsList);

            var emptyHint = new TextBlock
            {
                Text = "Eşleşen öğe bulunamadı.",
                Foreground = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),
                FontSize = 12,
                Margin = new Thickness(4, 6, 4, 4),
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(emptyHint);

            outer.Children.Add(body);
            root.Child = outer;
            w.Content = root;

            Action<SearchEntry> launch = entry =>
            {
                if (entry == null) return;
                w.Close();
                try { Process.Start(new ProcessStartInfo { FileName = entry.FullPath, UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show("Açılamadı: " + ex.Message); }
            };

            Action populate = () =>
            {
                string q = (queryBox.Text ?? "").Trim();
                placeholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                resultsList.Items.Clear();

                int shown = 0;
                foreach (var e in all)
                {
                    if (q.Length > 0 &&
                        e.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                        (e.FenceTitle == null || e.FenceTitle.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0))
                        continue;

                    var row = new Grid { Margin = new Thickness(2, 2, 2, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var ico = new Image
                    {
                        Width = 20,
                        Height = 20,
                        Source = Native.GetIconSource(e.FullPath, 20),
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    Grid.SetColumn(ico, 0);

                    var nameTxt = new TextBlock
                    {
                        Text = e.Name,
                        FontSize = 13,
                        Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(4, 0, 10, 0)
                    };
                    Grid.SetColumn(nameTxt, 1);

                    var badge = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x2B, 0x38, 0xBD, 0xF8)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0x38, 0xBD, 0xF8)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(8, 2, 8, 2),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = string.IsNullOrEmpty(e.FenceTitle) ? "Çit" : e.FenceTitle,
                            FontSize = 11,
                            Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC))
                        }
                    };
                    Grid.SetColumn(badge, 2);

                    row.Children.Add(ico);
                    row.Children.Add(nameTxt);
                    row.Children.Add(badge);

                    var item = new ListBoxItem { Content = row, Tag = e };
                    item.MouseLeftButtonUp += (s, ev) => launch(e);
                    resultsList.Items.Add(item);

                    shown++;
                    if (shown >= 10) break;
                }

                divider.Visibility = (shown > 0 || q.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
                resultsList.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
                emptyHint.Visibility = (shown == 0 && q.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
                if (shown > 0) resultsList.SelectedIndex = 0;
            };

            queryBox.TextChanged += (s, e) => populate();
            w.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { w.Close(); e.Handled = true; }
                else if (e.Key == Key.Down && resultsList.Items.Count > 0)
                {
                    resultsList.SelectedIndex = (resultsList.SelectedIndex + 1) % resultsList.Items.Count;
                    resultsList.ScrollIntoView(resultsList.SelectedItem);
                    e.Handled = true;
                }
                else if (e.Key == Key.Up && resultsList.Items.Count > 0)
                {
                    resultsList.SelectedIndex = (resultsList.SelectedIndex - 1 + resultsList.Items.Count) % resultsList.Items.Count;
                    resultsList.ScrollIntoView(resultsList.SelectedItem);
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && resultsList.SelectedItem is ListBoxItem li)
                {
                    launch(li.Tag as SearchEntry);
                    e.Handled = true;
                }
            };

            w.SourceInitialized += (s, e) =>
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(w).Handle;
                    bool glass;
                    int radius = Native.ApplyGlass(hwnd, 12, out glass);
                    root.CornerRadius = new CornerRadius(radius);

                    var srcHwnd = HwndSource.FromHwnd(hwnd);
                    if (srcHwnd != null && srcHwnd.CompositionTarget != null)
                        srcHwnd.CompositionTarget.BackgroundColor = Colors.Black;

                    var img = App.BlurredWallpaper;
                    if (img != null)
                    {
                        double k = App.WallScale;
                        root.Background = new ImageBrush(img)
                        {
                            Stretch = Stretch.Fill,
                            ViewboxUnits = BrushMappingMode.Absolute,
                            ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                            Viewport = new Rect(0, 0, 1, 1),
                            Viewbox = new Rect((w.Left - App.WallLeft) * k, (w.Top - App.WallTop) * k,
                                               Math.Max(1, w.Width * k), Math.Max(1, 360 * k))
                        };
                    }
                    else root.Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x13, 0x1C));
                }
                catch { }
            };

            w.Deactivated += (s, e) => { try { w.Close(); } catch { } };
            w.Closed += (s, e) => { _open = null; };
            w.Loaded += (s, e) => { populate(); queryBox.Focus(); };

            _open = w;
            w.Show();
            w.Activate();
        }
    }
}
