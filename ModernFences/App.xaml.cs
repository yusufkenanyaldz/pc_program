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
using System.Windows.Media.Animation;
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
        public int IconSize = 40;   // simge boyutu (px)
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
        public string AccentHex = "#38BDF8"; // üst ışık çizgisi vurgu rengi
        public bool ShowFilter = false;      // çit içi hızlı filtre çubuğu
        public string IconKey = "folder";    // başlık vektör simgesi ("none" = gizli)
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
        public int PageCount = 3;          // toplam sayfa sayısı (1..12)
        public bool DoubleClickHide = false; // masaüstüne çift tıkla gizle
        public bool ShowPageHud = true;      // yüzen alt komut çubuğu
        public List<string> PageNames = new List<string> { "İş", "Sayfa 2", "Sayfa 3" };
        public List<string> PageIcons = new List<string> { "work", "none", "none" };

        public void EnsurePages()
        {
            if (PageCount < 1) PageCount = 1;
            if (PageCount > 12) PageCount = 12;
            if (PageNames == null) PageNames = new List<string>();
            if (PageIcons == null) PageIcons = new List<string>();
            while (PageNames.Count < PageCount) PageNames.Add("Sayfa " + (PageNames.Count + 1));
            while (PageIcons.Count < PageCount) PageIcons.Add("none");
            if (PageNames.Count > PageCount) PageNames.RemoveRange(PageCount, PageNames.Count - PageCount);
            if (PageIcons.Count > PageCount) PageIcons.RemoveRange(PageCount, PageIcons.Count - PageCount);
            if (CurrentPage < 0) CurrentPage = 0;
            if (CurrentPage >= PageCount) CurrentPage = PageCount - 1;
        }

        public string GetPageLabel(int idx)
        {
            if (PageNames != null && idx >= 0 && idx < PageNames.Count && !string.IsNullOrWhiteSpace(PageNames[idx]))
                return PageNames[idx];
            return "Sayfa " + (idx + 1);
        }
        public List<string> DockPins = new List<string>();
        public double HudX = double.NaN;
        public double HudY = double.NaN;
        public bool HudAutoPeek = true;
        public bool DesktopWheelPages = true;   // masaüstünde fare tekerleğiyle sayfa çevir
        public bool DesktopTypeSearch = true;   // masaüstünde harf yazınca anında arama (ör. "eska")
        public bool NativeMenu = true;          // öğeye sağ tıkta Windows'un kendi menüsü
        public bool AutoSnapshot = true;        // ekran düzeni değişince otomatik düzen yedeği
        public bool DrawToCreate = false;       // masaüstünde sağ tuşla sürükleyerek çit çiz
        public string TutanakTemplate = "";     // şablon tutanak dosyası (.docx/.xlsx)
        public List<TutanakEntry> Tutanaklar = new List<TutanakEntry>();
    }

    public class TutanakEntry
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Label = "";
        public string Source = "";
        public string FolderPath = "";
        public int Status = 0; // 0=İnceleniyor, 1=Eksik Evrak, 2=Tamamlandı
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
        private PageSwitcherHud _pageHud;
        private SnapGuideOverlay _snapOverlay;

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
            // Ayrıca çit yerleşimi bu anda bozulabildiği için, DEĞİŞİKLİKTEN
            // ÖNCEKİ düzen otomatik yedeklenir; ikinci ekran çıkarıldığında
            // düzeni tek tıkla geri almak için tek şansımız bu.
            SystemEvents.DisplaySettingsChanged += (s, ev) =>
            {
                AutoSnapshotNow();
                Dispatcher.BeginInvoke(new Action(BuildWallpaper),
                    System.Windows.Threading.DispatcherPriority.Background);
            };

            // Masaüstüne dönüldüğünde Explorer WorkerW'yi öne alıyor ve
            // çitler onun arkasında kalıyordu. Masaüstü öne geldiğinde
            // pencereleri masaüstünün hemen üstüne geri koy.
            // Süre 1000 ms'de kalıyor: "Masaüstünü göster" köşesine basıldığında
            // Explorer WorkerW'yi öne alıyor ve bize hiç mesaj gelmiyor; çitleri
            // geri koyan tek şey bu zamanlayıcı. Asıl CPU sorunu süre değil,
            // her tıkta HER ÇİT için pencere listesini baştan taramaktı:
            // artık tarama tıkta bir kez yapılıp sonucu tüm pencereler paylaşıyor.
            _zWatch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1000) };
            // Koşulsuz: "Masaüstünü göster" köşesine tıklandığında ön plan
            // penceresi masaüstü OLMUYOR (görev çubuğu oluyor), bu yüzden
            // eski "yalnızca masaüstü öndeyse" koşulu çitleri kayıp bırakıyordu.
            _zWatch.Tick += (s, ev) =>
            {
                List<IntPtr> inSlot;
                IntPtr target = Native.ScanDesktopSlot(out inSlot);
                foreach (var w in _windows) w.NudgeZOrder(target, inSlot);
                if (_pageHud != null) _pageHud.NudgeZOrder(target, inSlot);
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
            if (Config.DoubleClickHide || Config.DesktopWheelPages || Config.DrawToCreate)
                InstallMouseHook();
            if (Config.DesktopTypeSearch) InstallKeyboardHook();
            StartSearchIndexer();
            _pageHud = new PageSwitcherHud(this);
            ApplyPageVisibility();
            SyncQuickAccessFolder();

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
                    _wallWatch.Interval < TimeSpan.FromSeconds(5))
                    _wallWatch.Interval = TimeSpan.FromSeconds(5);
                CheckWallpaperChanged();
            };
            _wallWatch.Start();
        }

        private int _wallChecking;

        /// <summary>
        /// İmza hesabı disk erişimi yapıyor (klasör listesi + dosya tarihleri).
        /// Bunu UI iş parçacığında yapmak arayüzü takılıyordu; artık arka planda
        /// hesaplanıyor ve yalnızca gerçekten değiştiğinde UI'ya dönülüyor.
        /// </summary>
        private void CheckWallpaperChanged()
        {
            if (Interlocked.Exchange(ref _wallChecking, 1) == 1) return;
            string known = _wallSignature;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    string now = Native.GetWallpaperSignature();
                    if (now != known)
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { if (Native.GetWallpaperSignature() != _wallSignature) BuildWallpaper(); }
                            catch (Exception ex) { LogError(ex); }
                        }), System.Windows.Threading.DispatcherPriority.Background);
                }
                catch { }
                finally { Interlocked.Exchange(ref _wallChecking, 0); }
            });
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
                menu.Items.Add("Hızlı Erişim Klasörünü Aç (ModernFences)").Click += (s, e) =>
                {
                    SyncQuickAccessFolder(forcePin: true);
                    try { Process.Start(new ProcessStartInfo { FileName = QuickAccessDir, UseShellExecute = true }); } catch { }
                };
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("Tümünü Göster").Click += (s, e) => ShowAllFences();
                menu.Items.Add("Pencereleri Yenile").Click += (s, e) => RebuildAllWindows();
                menu.Items.Add("Tümünü Gizle").Click += (s, e) => HideAllFences();
                menu.Items.Add("Yeni Pencere").Click += (s, e) => NewFence();

                // Dinamik sayfa alt menüsü
                var pageMenu = new Forms.ToolStripMenuItem("Sayfalar");
                pageMenu.DropDownOpening += (s, e) =>
                {
                    pageMenu.DropDownItems.Clear();
                    Config.EnsurePages();
                    for (int i = 0; i < Config.PageCount; i++)
                    {
                        int pg = i;
                        var it = new Forms.ToolStripMenuItem(Config.GetPageLabel(pg))
                        {
                            Checked = Config.CurrentPage == pg
                        };
                        it.Click += (s2, e2) => ShowPage(pg);
                        pageMenu.DropDownItems.Add(it);
                    }
                    if (Config.PageCount < 12)
                    {
                        pageMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
                        var addIt = new Forms.ToolStripMenuItem("+ Yeni Sayfa Ekle");
                        addIt.Click += (s2, e2) => AddPage(null);
                        pageMenu.DropDownItems.Add(addIt);
                    }
                };
                menu.Items.Add(pageMenu);

                menu.Items.Add("Düzen Yedekleri…").Click += (s, e) =>
                    SnapshotDialog.Show(this);

                menu.Items.Add("Kayıp Dosyaları Masaüstüne Kurtar…").Click += (s, e) =>
                {
                    int n = RecoverOrphanStores();
                    MessageBox.Show(
                        n == 0
                            ? "Kurtarılacak kayıp dosya bulunamadı."
                            : n + " dosya masaüstüne kurtarıldı.",
                        "Modern Fences");
                };

                var hudMenu = new Forms.ToolStripMenuItem("Alt Çubuğu Göster")
                {
                    Checked = Config.ShowPageHud,
                    CheckOnClick = true
                };
                hudMenu.Click += (s, e) => SetPageHudVisible(hudMenu.Checked);
                menu.Items.Add(hudMenu);

                var dbl = new Forms.ToolStripMenuItem("Masaüstüne çift tıkla gizle")
                {
                    Checked = Config.DoubleClickHide,
                    CheckOnClick = true
                };
                dbl.Click += (s, e) =>
                {
                    Config.DoubleClickHide = dbl.Checked;
                    RefreshMouseHook();
                    SaveConfig();
                };
                menu.Items.Add(dbl);

                var nat = new Forms.ToolStripMenuItem("Öğelerde Windows'un Kendi Sağ Tık Menüsü")
                {
                    Checked = Config.NativeMenu,
                    CheckOnClick = true
                };
                nat.Click += (s, e) => { Config.NativeMenu = nat.Checked; SaveConfig(); };
                menu.Items.Add(nat);

                var draw = new Forms.ToolStripMenuItem("Masaüstünde Sürükleyerek Çit Çiz (sağ tuş)")
                {
                    Checked = Config.DrawToCreate,
                    CheckOnClick = true
                };
                draw.Click += (s, e) =>
                {
                    Config.DrawToCreate = draw.Checked;
                    RefreshMouseHook();
                    SaveConfig();
                };
                menu.Items.Add(draw);

                var auto = new Forms.ToolStripMenuItem("Ekran Değişince Düzeni Otomatik Yedekle")
                {
                    Checked = Config.AutoSnapshot,
                    CheckOnClick = true
                };
                auto.Click += (s, e) => { Config.AutoSnapshot = auto.Checked; SaveConfig(); };
                menu.Items.Add(auto);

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

        // Hızlı Erişim (Quick Access) klasörü: tarayıcıdan "Dosya Yükle" dediğinde
        // tüm çitler gerçek adlarıyla sol menüde tek tıkla görünür (dosya kopyalamaz, NTFS junction).
        public static readonly string QuickAccessDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ModernFences");
        private static readonly string QuickAccessPinMarker = Path.Combine(BaseDir, ".qa_pinned");
        private readonly object _qaLock = new object();

        public void SyncQuickAccessFolder(bool forcePin = false)
        {
            FenceData[] snapshot;
            lock (_cfgLock) snapshot = Config.Fences.ToArray();
            ThreadPool.QueueUserWorkItem(_ => SyncQuickAccessWorker(snapshot, forcePin));
        }

        private void SyncQuickAccessWorker(FenceData[] fences, bool forcePin)
        {
            lock (_qaLock)
            {
                try
                {
                    Directory.CreateDirectory(QuickAccessDir);
                    var desired = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in fences)
                    {
                        string target = !string.IsNullOrWhiteSpace(f.PortalPath) ? f.PortalPath : StorePathFor(f);
                        if (string.IsNullOrWhiteSpace(target) || target.StartsWith("\\")) continue;
                        if (!Directory.Exists(target)) continue;

                        string clean = SanitizeFolderName(f.Title);
                        string linkName = clean;
                        int n = 2;
                        while (desired.ContainsKey(linkName)) linkName = clean + " (" + (n++) + ")";
                        desired[linkName] = target;
                    }

                    // Yalnızca artık kullanılmayan NTFS junction (ReparsePoint) bağlantılarını kaldır; gerçek dosyalara asla dokunma.
                    foreach (var existing in Directory.GetDirectories(QuickAccessDir))
                    {
                        try
                        {
                            if ((File.GetAttributes(existing) & FileAttributes.ReparsePoint) == 0) continue;
                            string nm = Path.GetFileName(existing);
                            if (!desired.ContainsKey(nm))
                                Directory.Delete(existing, false);
                        }
                        catch { }
                    }

                    foreach (var kv in desired)
                    {
                        string linkPath = Path.Combine(QuickAccessDir, kv.Key);
                        if (Directory.Exists(linkPath))
                        {
                            try
                            {
                                if ((File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0)
                                {
                                    Directory.Delete(linkPath, false);
                                }
                                else continue;
                            }
                            catch { continue; }
                        }
                        CreateDirectoryJunction(linkPath, kv.Value);
                    }

                    if (forcePin || !File.Exists(QuickAccessPinMarker))
                    {
                        if (PinFolderToQuickAccess(QuickAccessDir))
                        {
                            try
                            {
                                Directory.CreateDirectory(BaseDir);
                                File.WriteAllText(QuickAccessPinMarker, "1");
                            }
                            catch { }
                        }
                    }
                }
                catch (Exception ex) { LogError(ex); }
            }
        }

        private static string SanitizeFolderName(string title)
        {
            string s = string.IsNullOrWhiteSpace(title) ? "Çit" : title.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                s = s.Replace(c, '_');
            s = s.Trim('.', ' ');
            return string.IsNullOrEmpty(s) ? "Çit" : s;
        }

        private static void CreateDirectoryJunction(string linkPath, string targetPath)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c mklink /J \"" + linkPath + "\" \"" + targetPath + "\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(2000);
                }
            }
            catch { }
        }

        private static bool PinFolderToQuickAccess(string folderPath)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return false;
                object shell = Activator.CreateInstance(shellType);
                object folder = shellType.InvokeMember(
                    "NameSpace",
                    System.Reflection.BindingFlags.InvokeMethod,
                    null, shell, new object[] { folderPath });
                if (folder == null) return false;
                object self = folder.GetType().InvokeMember(
                    "Self",
                    System.Reflection.BindingFlags.GetProperty,
                    null, folder, null);
                if (self == null) return false;
                self.GetType().InvokeMember(
                    "InvokeVerb",
                    System.Reflection.BindingFlags.InvokeMethod,
                    null, self, new object[] { "pintohome" });
                return true;
            }
            catch { return false; }
        }

        private void OpenFence(FenceData d)
        {
            var w = new MainWindow(this, d);
            _windows.Add(w);
            w.Closed += (s, e) => _windows.Remove(w);
            w.Show();
        }

        /// <summary>Verilen ekran dikdörtgeninde yeni çit açar (çizerek oluşturma).</summary>
        public void NewFenceAt(double x, double y, double w, double h)
        {
            var d = new FenceData
            {
                Title = "YENİ PENCERE",
                X = (int)Math.Round(x),
                Y = (int)Math.Round(y),
                Width = (int)Math.Max(180, Math.Round(w)),
                Height = (int)Math.Max(120, Math.Round(h)),
                Page = Config.CurrentPage
            };
            lock (_cfgLock) Config.Fences.Add(d);
            OpenFence(d);
            SaveConfig();
            if (_pageHud != null) _pageHud.RefreshState(_allHidden);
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
            if (_pageHud != null) _pageHud.RefreshState(_allHidden);
        }

        public void NewPortalFence()
        {
            string folder = Native.PickFolder("Klasör portalı için klasör seçin");
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
            string title = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(title)) title = folder;
            var d = new FenceData
            {
                Title = title,
                PortalPath = folder,
                IconKey = "folder",
                X = 240 + _windows.Count * 32,
                Y = 140 + _windows.Count * 32,
                Page = Config.CurrentPage
            };
            lock (_cfgLock) Config.Fences.Add(d);
            OpenFence(d);
            SaveConfig();
            if (_pageHud != null) _pageHud.RefreshState(_allHidden);
        }

        public bool AreAnyExpandedOnPage()
        {
            foreach (var w in _windows)
                if (w.Data.Page == Config.CurrentPage && !w.Data.Collapsed)
                    return true;
            return false;
        }

        public void ToggleCollapseAllOnPage()
        {
            bool collapse = AreAnyExpandedOnPage();
            foreach (var w in _windows)
            {
                if (w.Data.Page != Config.CurrentPage) continue;
                w.Data.AutoHide = false;
                w.Data.Collapsed = collapse;
                w.ApplyAppearance();
            }
            SaveConfig();
            if (_pageHud != null) _pageHud.RefreshState(_allHidden);
        }

        public bool AreAllLockedOnPage()
        {
            bool any = false;
            foreach (var w in _windows)
            {
                if (w.Data.Page != Config.CurrentPage) continue;
                any = true;
                if (!w.Data.Locked) return false;
            }
            return any;
        }

        public void ToggleLockAllOnPage()
        {
            bool lockNow = !AreAllLockedOnPage();
            foreach (var w in _windows)
            {
                if (w.Data.Page != Config.CurrentPage) continue;
                w.Data.Locked = lockNow;
            }
            SaveConfig();
            if (_pageHud != null) _pageHud.RefreshState(_allHidden);
        }

        public int CountFencesOnPage(int page)
        {
            int c = 0;
            lock (_cfgLock)
            {
                foreach (var f in Config.Fences)
                    if (f.Page == page) c++;
            }
            return c;
        }

        public void NewNetworkPortalFence()
        {
            string unc = PromptDialog.Show(
                "Ağ paylaşımı yolu (örn. \\\\AHMET-PC\\Paylasim veya \\\\192.168.1.12\\Firmalar):",
                "Ağ Paylaşımı Portalı", "\\\\");
            if (string.IsNullOrWhiteSpace(unc) || unc.Trim() == "\\\\") return;
            unc = unc.Trim().TrimEnd('\\');
            string defaultTitle = Path.GetFileName(unc);
            if (string.IsNullOrWhiteSpace(defaultTitle)) defaultTitle = unc.TrimStart('\\');
            string title = PromptDialog.Show("Bu paylaşım kartının görünen adı (örn. Ahmet PC):", "Kart Adı", defaultTitle);
            if (string.IsNullOrWhiteSpace(title)) title = defaultTitle;

            var d = new FenceData
            {
                Title = title.Trim(),
                PortalPath = unc,
                IconKey = "globe",
                ListView = true,
                ShowFilter = true,
                Width = 360,
                Height = 440,
                X = 220 + _windows.Count * 32,
                Y = 120 + _windows.Count * 32,
                Page = Config.CurrentPage
            };
            lock (_cfgLock) Config.Fences.Add(d);
            OpenFence(d);
            SaveConfig();
            if (_pageHud != null) _pageHud.RefreshState(_allHidden);
            RebuildSearchIndexAsync();
        }

        public void AddTutanakItem(string label, string source, string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return;
            lock (_cfgLock)
            {
                foreach (var existing in Config.Tutanaklar)
                {
                    if (string.Equals(existing.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase))
                    {
                        TutanakDialog.Show(this);
                        return;
                    }
                }
                Config.Tutanaklar.Insert(0, new TutanakEntry
                {
                    Label = string.IsNullOrWhiteSpace(label) ? Path.GetFileName(folderPath) : label,
                    Source = source ?? "",
                    FolderPath = folderPath,
                    Status = 0
                });
            }
            SaveConfig();
            TutanakDialog.Show(this);
        }

        public void SetDesktopWheelPages(bool on)
        {
            Config.DesktopWheelPages = on;
            RefreshMouseHook();
            SaveConfig();
        }

        public void SetDesktopTypeSearch(bool on)
        {
            Config.DesktopTypeSearch = on;
            if (on) InstallKeyboardHook();
            else RemoveKeyboardHook();
            SaveConfig();
        }

        // ================= ARKA PLAN AĞ & PORTAL ARAMA DİZİNİ =================
        public class IndexedItem
        {
            public string Name;
            public string FullPath;
            public string DisplayPath;
            public string FenceTitle;
            public bool IsDir;
            public int Page;
        }

        private readonly object _indexLock = new object();
        private List<IndexedItem> _searchIndex = new List<IndexedItem>();
        private int _indexing;

        private long _indexBuiltTicks;   // arka iş parçacığından yazılır: Interlocked

        /// <summary>
        /// Eskiden her 2 dakikada bir bütün çit/portal ağacı (portallarda 3
        /// seviye derine) taranıyordu; kullanılmasa da sürekli disk ve CPU
        /// harcıyordu. Artık yalnızca arama penceresi açılırken, dizin
        /// bayatlamışsa yenilenir.
        /// </summary>
        private void StartSearchIndexer()
        {
            RebuildSearchIndexAsync();
        }

        /// <summary>Arama açılmadan önce çağrılır: dizin 30 sn'den eskiyse tazelenir.</summary>
        public void EnsureSearchIndexFresh()
        {
            long built = Interlocked.Read(ref _indexBuiltTicks);
            if (built == 0 || (DateTime.UtcNow.Ticks - built) >= TimeSpan.TicksPerSecond * 30)
                RebuildSearchIndexAsync();
        }

        public List<IndexedItem> GetSearchIndexSnapshot()
        {
            lock (_indexLock) return new List<IndexedItem>(_searchIndex);
        }

        public void RebuildSearchIndexAsync()
        {
            if (Interlocked.Exchange(ref _indexing, 1) == 1) return;
            var fencesCopy = new List<FenceData>();
            lock (_cfgLock)
            {
                foreach (var f in Config.Fences)
                {
                    fencesCopy.Add(new FenceData
                    {
                        Id = f.Id,
                        Title = f.Title,
                        PortalPath = f.PortalPath,
                        Page = f.Page
                    });
                }
            }
            System.Threading.Tasks.Task.Run(() =>
            {
                var built = new List<IndexedItem>();
                try
                {
                    foreach (var f in fencesCopy)
                    {
                        if (built.Count >= 3000) break;
                        bool isPortal = !string.IsNullOrEmpty(f.PortalPath);
                        string root = isPortal ? f.PortalPath : StorePathFor(f);
                        if (string.IsNullOrEmpty(root)) continue;
                        try
                        {
                            if (!Directory.Exists(root)) continue;
                            ScanDirIntoIndex(root, root, f.Title ?? "", f.Page, isPortal ? 3 : 1, 0, built);
                        }
                        catch { }
                    }
                    lock (_indexLock) _searchIndex = built;
                    Interlocked.Exchange(ref _indexBuiltTicks, DateTime.UtcNow.Ticks);
                }
                catch { }
                finally { Interlocked.Exchange(ref _indexing, 0); }
            });
        }

        private static void ScanDirIntoIndex(string root, string dir, string fenceTitle, int page, int maxDepth, int depth, List<IndexedItem> dst)
        {
            if (depth > maxDepth || dst.Count >= 3000) return;
            try
            {
                string relParent = dir.Length > root.Length
                    ? dir.Substring(root.Length).Trim('\\', '/')
                    : "";
                string displayBase = string.IsNullOrEmpty(relParent)
                    ? fenceTitle
                    : fenceTitle + " › " + relParent.Replace("\\", " › ");

                foreach (var sub in Directory.GetDirectories(dir))
                {
                    if (dst.Count >= 3000) return;
                    string name = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(name) || name.StartsWith(".")) continue;
                    dst.Add(new IndexedItem
                    {
                        Name = name,
                        FullPath = sub,
                        DisplayPath = displayBase,
                        FenceTitle = fenceTitle,
                        IsDir = true,
                        Page = page
                    });
                    if (depth < maxDepth)
                        ScanDirIntoIndex(root, sub, fenceTitle, page, maxDepth, depth + 1, dst);
                }

                // Dosyaları 2. seviyeye kadar ekle (firma/dönem içindeki tutanak ve PDF'ler)
                if (depth <= maxDepth)
                {
                    foreach (var file in Directory.GetFiles(dir))
                    {
                        if (dst.Count >= 3000) return;
                        string name = Path.GetFileName(file);
                        if (string.IsNullOrEmpty(name) || name.StartsWith("~$")) continue;
                        dst.Add(new IndexedItem
                        {
                            Name = name,
                            FullPath = file,
                            DisplayPath = displayBase,
                            FenceTitle = fenceTitle,
                            IsDir = false,
                            Page = page
                        });
                    }
                }
            }
            catch { }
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
                    if (Native.IsRecycleBinEntry(dir))
                    {
                        Directory.Delete(dir, true);
                        Native.SetDesktopRecycleBinHidden(false);
                        continue;
                    }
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

        // Taşı; bulut dosyalarında (OneDrive/Google Drive/iCloud) veya farklı disk/köklerde
        // Windows Kabuğu (SHFileOperation) ile doğal indirme + taşıma yapar, gerekirse kopyala+sil'e düşer.
        public static void MovePath(string src, string dst, bool isDir)
        {
            try
            {
                // Bulut yer tutucusuysa (Files On-Demand) doğrudan Windows Kabuğu üzerinden taşı
                if (Native.IsCloudPlaceholder(src))
                {
                    if (Native.ShellMoveOrCopy(src, dst, false)) return;
                }

                try
                {
                    if (isDir) Directory.Move(src, dst);
                    else File.Move(src, dst);
                    return;
                }
                catch (IOException) { }                     // farklı disk / OneDrive kökü / bulut hatası
                catch (UnauthorizedAccessException) { }     // Move izni yok, kabuk veya kopyalama olabilir

                // Kabuk taşıması (OneDrive alt klasörleri ve farklı sürücüler dahil)
                if (Native.ShellMoveOrCopy(src, dst, false)) return;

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

        // Yalnızca kopyalamaya izin veren bulut/sanal kaynaklar için kopyalama
        public static void CopyPath(string src, string dst, bool isDir)
        {
            try
            {
                if (Native.ShellMoveOrCopy(src, dst, true)) return;
                if (isDir) CopyDirectory(src, dst);
                else File.Copy(src, dst, false);
            }
            finally
            {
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
                    else if (line.StartsWith("PAGECOUNT="))
                    {
                        cfg.PageCount = ParseInt(line.Substring("PAGECOUNT=".Length), 3);
                    }
                    else if (line.StartsWith("DBLCLICKHIDE="))
                    {
                        cfg.DoubleClickHide = line.EndsWith("1");
                    }
                    else if (line.StartsWith("SHOWPAGEHUD="))
                    {
                        cfg.ShowPageHud = line.EndsWith("1");
                    }
                    else if (line.StartsWith("PAGENAMES="))
                    {
                        var parts = line.Substring("PAGENAMES=".Length).Split('|');
                        cfg.PageNames = new List<string>();
                        for (int pi = 0; pi < parts.Length && pi < 12; pi++)
                        {
                            string nm = Uri.UnescapeDataString(parts[pi]);
                            cfg.PageNames.Add(string.IsNullOrWhiteSpace(nm) ? ("Sayfa " + (pi + 1)) : nm);
                        }
                        if (cfg.PageNames.Count > cfg.PageCount) cfg.PageCount = cfg.PageNames.Count;
                    }
                    else if (line.StartsWith("PAGEICONS="))
                    {
                        var parts = line.Substring("PAGEICONS=".Length).Split('|');
                        cfg.PageIcons = new List<string>();
                        for (int pi = 0; pi < parts.Length && pi < 12; pi++)
                        {
                            string ik = Uri.UnescapeDataString(parts[pi]);
                            cfg.PageIcons.Add(string.IsNullOrWhiteSpace(ik) ? "none" : ik);
                        }
                    }
                    else if (line.StartsWith("HUDPOS="))
                    {
                        var parts = line.Substring("HUDPOS=".Length).Split('|');
                        if (parts.Length >= 2)
                        {
                            double hx, hy;
                            if (double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out hx) &&
                                double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out hy))
                            {
                                cfg.HudX = hx;
                                cfg.HudY = hy;
                            }
                        }
                    }
                    else if (line.StartsWith("HUDAUTOHIDE="))
                    {
                        cfg.HudAutoPeek = line.EndsWith("1");
                    }
                    else if (line.StartsWith("DOCKPIN="))
                    {
                        string pin = Uri.UnescapeDataString(line.Substring("DOCKPIN=".Length));
                        if (!string.IsNullOrWhiteSpace(pin) && cfg.DockPins.Count < 6 && !cfg.DockPins.Contains(pin))
                            cfg.DockPins.Add(pin);
                    }
                    else if (line.StartsWith("DESKWHEEL="))
                    {
                        cfg.DesktopWheelPages = line.EndsWith("1");
                    }
                    else if (line.StartsWith("DESKTYPE="))
                    {
                        cfg.DesktopTypeSearch = line.EndsWith("1");
                    }
                    else if (line.StartsWith("NATIVEMENU="))
                    {
                        cfg.NativeMenu = line.EndsWith("1");
                    }
                    else if (line.StartsWith("AUTOSNAP="))
                    {
                        cfg.AutoSnapshot = line.EndsWith("1");
                    }
                    else if (line.StartsWith("DRAWCREATE="))
                    {
                        cfg.DrawToCreate = line.EndsWith("1");
                    }
                    else if (line.StartsWith("TUTANAKTEMPLATE="))
                    {
                        cfg.TutanakTemplate = Uri.UnescapeDataString(line.Substring("TUTANAKTEMPLATE=".Length));
                    }
                    else if (line.StartsWith("TUTANAK|"))
                    {
                        var p = line.Split('|');
                        if (p.Length >= 5)
                            cfg.Tutanaklar.Add(new TutanakEntry
                            {
                                Id = p[1],
                                Label = Uri.UnescapeDataString(p[2]),
                                Source = Uri.UnescapeDataString(p[3]),
                                FolderPath = Uri.UnescapeDataString(p[4]),
                                Status = p.Length >= 6 ? ParseInt(p[5], 0) : 0
                            });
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
                                fd.IconSize = ParseInt(p[13], 40);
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
                            if (p.Length >= 24 && !string.IsNullOrWhiteSpace(p[23]))
                            {
                                fd.AccentHex = Uri.UnescapeDataString(p[23]);
                            }
                            if (p.Length >= 25)
                            {
                                fd.ShowFilter = p[24] == "1";
                            }
                            if (p.Length >= 26 && !string.IsNullOrWhiteSpace(p[25]))
                            {
                                fd.IconKey = Uri.UnescapeDataString(p[25]);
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
                SyncQuickAccessFolder();
            }
            catch (Exception ex) { LogError(ex); }
        }

        private string BuildConfigText()
        {
            lock (_cfgLock)
            {
                var sb = new StringBuilder();
                sb.AppendLine("STARTWITHWINDOWS=" + (Config.StartWithWindows ? "1" : "0"));
                Config.EnsurePages();
                sb.AppendLine("CURRENTPAGE=" + Config.CurrentPage);
                sb.AppendLine("PAGECOUNT=" + Config.PageCount);
                sb.AppendLine("DBLCLICKHIDE=" + (Config.DoubleClickHide ? "1" : "0"));
                sb.AppendLine("SHOWPAGEHUD=" + (Config.ShowPageHud ? "1" : "0"));
                var escNames = new string[Config.PageCount];
                var escIcons = new string[Config.PageCount];
                for (int pi = 0; pi < Config.PageCount; pi++)
                {
                    escNames[pi] = Uri.EscapeDataString(Config.GetPageLabel(pi));
                    string ik = (pi < Config.PageIcons.Count && !string.IsNullOrWhiteSpace(Config.PageIcons[pi]))
                        ? Config.PageIcons[pi] : "none";
                    escIcons[pi] = Uri.EscapeDataString(ik);
                }
                sb.AppendLine("PAGENAMES=" + string.Join("|", escNames));
                sb.AppendLine("PAGEICONS=" + string.Join("|", escIcons));
                if (!double.IsNaN(Config.HudX) && !double.IsNaN(Config.HudY))
                    sb.AppendLine("HUDPOS="
                        + Config.HudX.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|"
                        + Config.HudY.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sb.AppendLine("HUDAUTOHIDE=" + (Config.HudAutoPeek ? "1" : "0"));
                sb.AppendLine("NATIVEMENU=" + (Config.NativeMenu ? "1" : "0"));
                sb.AppendLine("AUTOSNAP=" + (Config.AutoSnapshot ? "1" : "0"));
                sb.AppendLine("DRAWCREATE=" + (Config.DrawToCreate ? "1" : "0"));
                if (Config.DockPins != null)
                    foreach (var pin in Config.DockPins)
                        if (!string.IsNullOrWhiteSpace(pin))
                            sb.AppendLine("DOCKPIN=" + Uri.EscapeDataString(pin));
                sb.AppendLine("DESKWHEEL=" + (Config.DesktopWheelPages ? "1" : "0"));
                sb.AppendLine("DESKTYPE=" + (Config.DesktopTypeSearch ? "1" : "0"));
                if (!string.IsNullOrWhiteSpace(Config.TutanakTemplate))
                    sb.AppendLine("TUTANAKTEMPLATE=" + Uri.EscapeDataString(Config.TutanakTemplate));
                if (Config.Tutanaklar != null)
                    foreach (var t in Config.Tutanaklar)
                        sb.AppendLine(string.Join("|",
                            "TUTANAK",
                            t.Id ?? "",
                            Uri.EscapeDataString(t.Label ?? ""),
                            Uri.EscapeDataString(t.Source ?? ""),
                            Uri.EscapeDataString(t.FolderPath ?? ""),
                            t.Status.ToString()));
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
                        f.ListView ? "1" : "0",
                        Uri.EscapeDataString(string.IsNullOrWhiteSpace(f.AccentHex) ? "#38BDF8" : f.AccentHex),
                        f.ShowFilter ? "1" : "0",
                        Uri.EscapeDataString(string.IsNullOrWhiteSpace(f.IconKey) ? "folder" : f.IconKey)));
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
                // Ctrl+Alt+H = tümünü gizle/göster,  Ctrl+Alt+F = öne getir (peek),  Ctrl+Alt+Space = hızlı arama
                RegisterHotKey(_hotkeySource.Handle, HK_HIDE, MOD_CONTROL | MOD_ALT, 0x48);
                RegisterHotKey(_hotkeySource.Handle, HK_PEEK, MOD_CONTROL | MOD_ALT, 0x46);
                RegisterHotKey(_hotkeySource.Handle, HK_SEARCH, MOD_CONTROL | MOD_ALT, 0x20);
            }
            catch { }
        }

        private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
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

        /// <summary>
        /// Sürekli çalışan arka plan işlerinin dökümü. CPU sorusu geldiğinde
        /// hangi özelliğin sistem çapında kanca kurduğunu buradan görebiliriz.
        /// </summary>
        public string LoadDiagnostics
        {
            get
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("çit penceresi: ").Append(_windows.Count).Append("\n");
                sb.Append("fare kancası (sistem çapında): ")
                  .Append(_mouseHook != IntPtr.Zero ? "AÇIK" : "kapalı");
                if (_mouseHook != IntPtr.Zero)
                {
                    var nedenler = new List<string>();
                    if (Config.DesktopWheelPages) nedenler.Add("tekerlekle sayfa");
                    if (Config.DoubleClickHide) nedenler.Add("çift tıkla gizle");
                    if (Config.DrawToCreate) nedenler.Add("çizerek çit");
                    sb.Append("  ← ").Append(string.Join(", ", nedenler));
                }
                sb.Append("\n");
                sb.Append("klavye kancası (sistem çapında): ")
                  .Append(_keyHook != IntPtr.Zero ? "AÇIK  ← masaüstünde yazarak ara" : "kapalı").Append("\n");
                sb.Append("z-sırası bekçisi: ")
                  .Append(_zWatch != null && _zWatch.IsEnabled
                      ? ((int)_zWatch.Interval.TotalMilliseconds) + " ms"
                      : "kapalı").Append("\n");
                sb.Append("duvar kâğıdı yoklaması: ")
                  .Append(_wallWatch != null && _wallWatch.IsEnabled
                      ? ((int)_wallWatch.Interval.TotalMilliseconds) + " ms (arka iş parçacığı)"
                      : "kapalı").Append("\n");
                sb.Append("arama dizini: istek üzerine (düzenli tarama yok)\n");
                sb.Append("windows sağ tık menüsü: ").Append(Config.NativeMenu ? "açık" : "kapalı").Append("\n");
                sb.Append("sürükleyerek çit çiz: ").Append(Config.DrawToCreate ? "açık" : "kapalı").Append("\n");
                sb.Append("otomatik düzen yedeği: ").Append(Config.AutoSnapshot ? "açık" : "kapalı")
                  .Append("  (yedek sayısı: ").Append(GetSnapshots().Count).Append(")");
                return sb.ToString();
            }
        }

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
                bool wasVis = w.IsVisible;
                if (vis)
                {
                    w.Show();
                    if (!wasVis) w.PlayEntranceAnimation();
                }
                else w.Hide();
                w.RefreshTabs();
            }
            if (_pageHud != null) _pageHud.RefreshState(_allHidden);
        }

        public void SetPageHudVisible(bool on)
        {
            Config.ShowPageHud = on;
            if (_pageHud != null) _pageHud.RefreshState(_allHidden);
            SaveConfig();
        }

        public void UpdateSnapGuides(MainWindow moving, out double? snapX, out double? snapY)
        {
            snapX = null;
            snapY = null;
            if (moving == null) return;

            var others = new List<Rect>();
            foreach (var w in _windows)
            {
                if (w == moving || !w.IsVisible) continue;
                others.Add(new Rect(w.Left, w.Top, w.ActualWidth > 0 ? w.ActualWidth : w.Width,
                                    w.ActualHeight > 0 ? w.ActualHeight : w.Height));
            }
            if (others.Count == 0) { HideSnapGuides(); return; }

            var m = new Rect(moving.Left, moving.Top,
                             moving.ActualWidth > 0 ? moving.ActualWidth : moving.Width,
                             moving.ActualHeight > 0 ? moving.ActualHeight : moving.Height);

            const double tol = 10.0;
            const double gap = 12.0;

            double? guideX = null, guideY = null;
            double bestDx = tol + 1, bestDy = tol + 1;
            Rect? gapRect = null;
            string gapLabel = null;

            foreach (var o in others)
            {
                // Dikey kenar hizalamaları (Left/Right) + 12px boşluk yapışması
                double[] xTargets = { o.Left, o.Right - m.Width, o.Right + gap, o.Left - m.Width - gap };
                double[] xLines   = { o.Left, o.Right,           o.Right + gap, o.Left - gap };
                for (int i = 0; i < xTargets.Length; i++)
                {
                    double dx = Math.Abs(m.Left - xTargets[i]);
                    if (dx < bestDx)
                    {
                        bestDx = dx;
                        snapX = xTargets[i];
                        guideX = xLines[i];
                        if (i == 2) { gapRect = new Rect(o.Right, Math.Max(m.Top, o.Top), gap, Math.Max(20, Math.Min(m.Bottom, o.Bottom) - Math.Max(m.Top, o.Top))); gapLabel = "12 px"; }
                        else if (i == 3) { gapRect = new Rect(o.Left - gap, Math.Max(m.Top, o.Top), gap, Math.Max(20, Math.Min(m.Bottom, o.Bottom) - Math.Max(m.Top, o.Top))); gapLabel = "12 px"; }
                        else { gapRect = null; gapLabel = null; }
                    }
                }

                // Yatay kenar hizalamaları (Top/Bottom) + 12px boşluk yapışması
                double[] yTargets = { o.Top, o.Bottom - m.Height, o.Bottom + gap, o.Top - m.Height - gap };
                double[] yLines   = { o.Top, o.Bottom,            o.Bottom + gap, o.Top - gap };
                for (int i = 0; i < yTargets.Length; i++)
                {
                    double dy = Math.Abs(m.Top - yTargets[i]);
                    if (dy < bestDy)
                    {
                        bestDy = dy;
                        snapY = yTargets[i];
                        guideY = yLines[i];
                    }
                }
            }

            if (guideX.HasValue || guideY.HasValue)
            {
                if (_snapOverlay == null) _snapOverlay = new SnapGuideOverlay();
                _snapOverlay.ShowGuides(guideX, guideY, gapRect, gapLabel);
            }
            else HideSnapGuides();
        }

        public void HideSnapGuides()
        {
            if (_snapOverlay != null) _snapOverlay.HideGuides();
        }

        public void ShowPage(int page)
        {
            Config.EnsurePages();
            if (page < 0) page = 0;
            if (page >= Config.PageCount) page = Config.PageCount - 1;
            bool changed = Config.CurrentPage != page;
            Config.CurrentPage = page;
            _allHidden = false;
            ApplyPageVisibility();
            if (changed && _pageHud != null) _pageHud.PulsePageIndicator();
            SaveConfig();
        }

        public int AddPage(string name)
        {
            Config.EnsurePages();
            if (Config.PageCount >= 12) return Config.PageCount - 1;
            int idx = Config.PageCount;
            Config.PageCount++;
            Config.PageNames.Add(string.IsNullOrWhiteSpace(name) ? ("Sayfa " + (idx + 1)) : name.Trim());
            Config.PageIcons.Add("none");
            ShowPage(idx);
            return idx;
        }

        public void DeletePage(int pageIndex)
        {
            Config.EnsurePages();
            if (Config.PageCount <= 1 || pageIndex < 0 || pageIndex >= Config.PageCount) return;

            int fallbackPage = pageIndex > 0 ? pageIndex - 1 : 0;
            foreach (var f in Config.Fences)
            {
                if (f.Page == pageIndex) f.Page = fallbackPage;
                else if (f.Page > pageIndex) f.Page--;
            }

            Config.PageNames.RemoveAt(pageIndex);
            Config.PageIcons.RemoveAt(pageIndex);
            Config.PageCount--;
            if (Config.CurrentPage >= Config.PageCount) Config.CurrentPage = Config.PageCount - 1;
            else if (Config.CurrentPage > pageIndex) Config.CurrentPage--;
            else if (Config.CurrentPage == pageIndex) Config.CurrentPage = fallbackPage;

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

        public const string AutoSnapshotPrefix = "oto-";
        private DateTime _lastAutoSnap = DateTime.MinValue;

        /// <summary>
        /// Ekran düzeni değişmeden önceki yerleşimi yedekler. Takılıp çıkarılan
        /// bir monitör saniyeler içinde birkaç olay üretebildiği için 30 saniyede
        /// bir alınır; en yeni 5 otomatik yedek saklanır.
        /// </summary>
        public void AutoSnapshotNow()
        {
            try
            {
                if (!Config.AutoSnapshot) return;
                if ((DateTime.UtcNow - _lastAutoSnap).TotalSeconds < 30) return;
                _lastAutoSnap = DateTime.UtcNow;

                SaveSnapshot(AutoSnapshotPrefix + DateTime.Now.ToString("yyyy-MM-dd HH.mm"));

                // Eskileri temizle: yalnızca son 5 otomatik yedek kalsın.
                var autos = new List<string>();
                foreach (var n in GetSnapshots())
                    if (n.StartsWith(AutoSnapshotPrefix, StringComparison.Ordinal)) autos.Add(n);
                autos.Sort(StringComparer.Ordinal);
                for (int i = 0; i < autos.Count - 5; i++)
                {
                    try { File.Delete(Path.Combine(SnapshotsDir, autos[i] + ".txt")); }
                    catch { }
                }
            }
            catch (Exception ex) { LogError(ex); }
        }

        public List<string> GetSnapshots()
        {
            var list = new List<string>();
            try
            {
                if (Directory.Exists(SnapshotsDir))
                {
                    var files = new List<FileInfo>();
                    foreach (var f in Directory.GetFiles(SnapshotsDir, "*.txt"))
                        files.Add(new FileInfo(f));
                    files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                    foreach (var fi in files)
                        list.Add(Path.GetFileNameWithoutExtension(fi.Name));
                }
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

        /// <summary>
        /// Çitler herhangi bir sebeple ekranda görünmez kalırsa, uygulamadan
        /// çıkmadan hepsini bellekteki düzenden yeniden kurar. Öğelere dokunmaz.
        /// </summary>
        public void RebuildAllWindows()
        {
            try
            {
                Native.InvalidateDesktopCaches();
                foreach (var w in _windows.ToArray())
                {
                    try { w.Close(); } catch (Exception ex) { LogError(ex); }
                }
                _windows.Clear();
                _allHidden = false;
                foreach (var d in Config.Fences.ToArray()) OpenFence(d);
                ApplyPageVisibility();
            }
            catch (Exception ex) { LogError(ex); }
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
        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")]
        private static extern bool GetKeyboardState(byte[] lpKeyState);
        [DllImport("user32.dll")]
        private static extern int ToUnicode(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff, int cchBuff, uint wFlags);

        private LowLevelMouseProc _mouseProc;
        private IntPtr _mouseHook = IntPtr.Zero;
        private LowLevelMouseProc _keyProc;
        private IntPtr _keyHook = IntPtr.Zero;
        private int _lastDownTick;
        private int _lastDownX;
        private int _lastDownY;
        private int _lastWheelTick;
        private const uint LVM_GETSELECTEDCOUNT = 0x1032;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hWnd);
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MOUSEMOVE = 0x0200;

        /// <summary>Fare kancasini, onu isteyen ozelliklerden en az biri acikken kurar.</summary>
        private void RefreshMouseHook()
        {
            if (Config.DoubleClickHide || Config.DesktopWheelPages || Config.DrawToCreate)
                InstallMouseHook();
            else
                RemoveMouseHook();
        }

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

        private void InstallKeyboardHook()
        {
            try
            {
                if (_keyHook != IntPtr.Zero) return;
                _keyProc = KeyboardHookProc;
                _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc,
                    GetModuleHandle(null), 0);
            }
            catch { }
        }

        private void RemoveKeyboardHook()
        {
            try
            {
                if (_keyHook != IntPtr.Zero) { UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
            }
            catch { }
        }

        private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    int msg = wParam.ToInt32();
                    if (msg == WM_LBUTTONDOWN && Config.DoubleClickHide)
                    {
                        var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        int now = Environment.TickCount;
                        bool sameSpot = Math.Abs(info.pt.X - _lastDownX) <= 8 && Math.Abs(info.pt.Y - _lastDownY) <= 8;
                        if (now - _lastDownTick <= (int)GetDoubleClickTime() && sameSpot)
                        {
                            _lastDownTick = 0;
                            if (IsDesktopUnderCursor())
                            {
                                // İkinci tıklama SysListView32 tarafından işlendikten sonra seçili simge yoksa (yalnızca boşluksa) gizle/göster
                                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                                {
                                    if (IsEmptyDesktopUnderCursor()) ToggleHideAll();
                                }));
                            }
                        }
                        else
                        {
                            _lastDownTick = now;
                            _lastDownX = info.pt.X;
                            _lastDownY = info.pt.Y;
                        }
                    }
                    else if (msg == WM_RBUTTONDOWN && Config.DrawToCreate)
                    {
                        // Masaüstünde boş alanda sağ tuşa basıldı: sürüklemeye
                        // dönüşürse çit çizeriz. Basılı tutma TEK BAŞINA bir şey
                        // yapmaz; kullanıcı kıpırdamazsa Explorer'ın kendi menüsü
                        // normal şekilde açılır (olayı yutmuyoruz).
                        var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        if (IsEmptyDesktopUnderCursor())
                        {
                            _drawDownX = info.pt.X;
                            _drawDownY = info.pt.Y;
                            _drawArmed = true;
                            _drawing = false;
                        }
                        else _drawArmed = false;
                    }
                    else if (msg == WM_MOUSEMOVE && _drawArmed)
                    {
                        var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        int dx = Math.Abs(info.pt.X - _drawDownX);
                        int dy = Math.Abs(info.pt.Y - _drawDownY);
                        if (_drawing || dx > 12 || dy > 12)
                        {
                            _drawing = true;
                            int x = info.pt.X, y = info.pt.Y;
                            Dispatcher.BeginInvoke(new Action(() => ShowDrawBox(x, y)));
                        }
                    }
                    else if (msg == WM_RBUTTONUP && _drawArmed)
                    {
                        _drawArmed = false;
                        if (_drawing)
                        {
                            _drawing = false;
                            var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                            int x = info.pt.X, y = info.pt.Y;
                            Dispatcher.BeginInvoke(new Action(() => FinishDrawBox(x, y)));
                            // Sürükleme oldu: Explorer'ın masaüstü menüsü AÇILMASIN.
                            // (Sürükleme olmadıysa buraya hiç girmeyiz, menü normal açılır.)
                            return new IntPtr(1);
                        }
                    }
                    else if (msg == WM_MOUSEWHEEL && Config.DesktopWheelPages)
                    {
                        int now = Environment.TickCount;
                        if (now - _lastWheelTick >= 220 && IsDesktopUnderCursor())
                        {
                            var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                            short delta = (short)((info.mouseData >> 16) & 0xFFFF);
                            if (delta != 0)
                            {
                                _lastWheelTick = now;
                                Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    Config.EnsurePages();
                                    if (Config.PageCount <= 1) return;
                                    int step = delta < 0 ? 1 : (Config.PageCount - 1);
                                    ShowPage((Config.CurrentPage + step) % Config.PageCount);
                                }));
                            }
                        }
                    }
                }
            }
            catch { }
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        // Masaüstündeyken harf/rakam yazmaya başlayınca (ör. "eska") Spotlight'ı anında açar.
        private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && wParam.ToInt32() == WM_KEYDOWN && Config.DesktopTypeSearch && !QuickSearchDialog.IsOpen)
                {
                    // Yalnızca masaüstü ön plandaysa ve Ctrl/Alt/Win basılı DEĞİLSE
                    bool modDown = (GetAsyncKeyState(0x11) & 0x8000) != 0  // Ctrl
                                || (GetAsyncKeyState(0x12) & 0x8000) != 0  // Alt
                                || (GetAsyncKeyState(0x5B) & 0x8000) != 0  // LWin
                                || (GetAsyncKeyState(0x5C) & 0x8000) != 0; // RWin
                    if (!modDown && Native.IsDesktopReadyForTypeSearch())
                    {
                        var kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        var ks = new byte[256];
                        if ((GetAsyncKeyState(0x10) & 0x8000) != 0) ks[0x10] = 0x80; // Shift
                        var sb = new StringBuilder(4);
                        int res = ToUnicode(kb.vkCode, kb.scanCode, ks, sb, sb.Capacity, 0);
                        if (res == 1)
                        {
                            char ch = sb[0];
                            if (char.IsLetterOrDigit(ch))
                            {
                                string initial = ch.ToString();
                                Dispatcher.BeginInvoke(new Action(() => QuickSearchDialog.Show(this, initial)));
                                return new IntPtr(1);
                            }
                        }
                    }
                }
            }
            catch { }
            return CallNextHookEx(_keyHook, nCode, wParam, lParam);
        }

        // --- çizerek oluşturma durumu ---
        private bool _drawArmed;
        private bool _drawing;
        private int _drawDownX, _drawDownY;
        private DrawBoxOverlay _drawOverlay;

        private void ShowDrawBox(int x, int y)
        {
            try
            {
                if (_drawOverlay == null) _drawOverlay = new DrawBoxOverlay();
                _drawOverlay.Update(_drawDownX, _drawDownY, x, y);
            }
            catch (Exception ex) { LogError(ex); }
        }

        private void FinishDrawBox(int x, int y)
        {
            try
            {
                if (_drawOverlay != null) _drawOverlay.HideBox();
                double dipX, dipY, dipW, dipH;
                DrawBoxOverlay.ToDip(_drawDownX, _drawDownY, x, y,
                                     out dipX, out dipY, out dipW, out dipH);
                if (dipW < 80 || dipH < 60) return;   // kazara küçük sürükleme
                NewFenceAt(dipX, dipY, dipW, dipH);
            }
            catch (Exception ex) { LogError(ex); }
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
                if (cls == "SysListView32")
                {
                    // Yalnızca masaüstü listesi (ebeveyni SHELLDLL_DefView); normal Dosya Gezgini değil
                    IntPtr par = GetParent(h);
                    if (par == IntPtr.Zero) return false;
                    var psb = new System.Text.StringBuilder(64);
                    GetClassName(par, psb, psb.Capacity);
                    return psb.ToString() == "SHELLDLL_DefView";
                }
                return cls == "SHELLDLL_DefView" || cls == "Progman" || cls == "WorkerW";
            }
            catch { return false; }
        }

        private static bool IsEmptyDesktopUnderCursor()
        {
            try
            {
                POINT p;
                if (!GetCursorPos(out p)) return false;
                IntPtr h = WindowFromPoint(p);
                var sb = new System.Text.StringBuilder(64);
                GetClassName(h, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls == "SysListView32")
                {
                    IntPtr par = GetParent(h);
                    if (par == IntPtr.Zero) return false;
                    var psb = new System.Text.StringBuilder(64);
                    GetClassName(par, psb, psb.Capacity);
                    if (psb.ToString() != "SHELLDLL_DefView") return false;
                    // Masaüstünde bir klasör/simgeye tıklandıysa seçili öğe sayısı >= 1 olur
                    int selected = SendMessage(h, LVM_GETSELECTEDCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
                    return selected == 0;
                }
                return cls == "SHELLDLL_DefView" || cls == "Progman" || cls == "WorkerW";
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
                if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
                if (_hotkeySource != null)
                {
                    UnregisterHotKey(_hotkeySource.Handle, HK_HIDE);
                    UnregisterHotKey(_hotkeySource.Handle, HK_PEEK);
                    UnregisterHotKey(_hotkeySource.Handle, HK_SEARCH);
                    _hotkeySource.Dispose();
                }
                if (_pageHud != null) { _pageHud.Close(); _pageHud = null; }
                if (_snapOverlay != null) { _snapOverlay.Close(); _snapOverlay = null; }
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
    /// <summary>
    /// Çit başlıkları için emoji kullanmadan çizilmiş 24x24 vektör simgeler.
    /// </summary>
    internal static class FenceIcons
    {
        public struct Def
        {
            public string Key;
            public string Label;
            public string Data;
            public Def(string k, string l, string d) { Key = k; Label = l; Data = d; }
        }

        public static readonly Def[] All =
        {
            new Def("none",     "Yok",          ""),
            new Def("folder",   "Klasör",       "M 3,6.5 C 3,5.4 3.9,4.5 5,4.5 L 9.5,4.5 L 11.5,6.8 L 19,6.8 C 20.1,6.8 21,7.7 21,8.8 L 21,17.5 C 21,18.6 20.1,19.5 19,19.5 L 5,19.5 C 3.9,19.5 3,18.6 3,17.5 Z"),
            new Def("apps",     "Uygulamalar",  "M 4,4 L 10,4 L 10,10 L 4,10 Z M 14,4 L 20,4 L 20,10 L 14,10 Z M 4,14 L 10,14 L 10,20 L 4,20 Z M 14,14 L 20,14 L 20,20 L 14,20 Z"),
            new Def("work",     "İş",           "M 3.5,8.5 L 20.5,8.5 L 20.5,19.5 L 3.5,19.5 Z M 8.5,8.5 L 8.5,5.5 L 15.5,5.5 L 15.5,8.5 M 3.5,13 L 20.5,13"),
            new Def("game",     "Oyun",         "M 6,7.5 L 18,7.5 C 20.2,7.5 21.5,9.5 21.5,12 L 21,16.5 C 20.8,18 19.6,19 18.2,18.5 L 15.5,16 L 8.5,16 L 5.8,18.5 C 4.4,19 3.2,18 3,16.5 L 2.5,12 C 2.5,9.5 3.8,7.5 6,7.5 Z M 7.5,10.5 L 7.5,13.5 M 6,12 L 9,12 M 16.5,11 L 16.5,11.1 M 18.5,12.5 L 18.5,12.6"),
            new Def("code",     "Kod",          "M 8,7 L 3,12 L 8,17 M 16,7 L 21,12 L 16,17 M 13.5,5 L 10.5,19"),
            new Def("media",    "Medya",        "M 3.5,5.5 L 20.5,5.5 L 20.5,18.5 L 3.5,18.5 Z M 4.5,16.5 L 9.5,11.5 L 13,15 L 16,12 L 19.5,16.5 M 8.5,9.5 A 1.2,1.2 0 1 0 8.51,9.5 Z"),
            new Def("music",    "Müzik",        "M 9,17.5 A 2.2,2.2 0 1 0 9.01,17.5 Z M 18,15.5 A 2.2,2.2 0 1 0 18.01,15.5 Z M 11.2,17.5 L 11.2,6.5 L 20.2,4.5 L 20.2,15.5 M 11.2,10.5 L 20.2,8.5"),
            new Def("docs",     "Belgeler",     "M 6,3.5 L 14,3.5 L 18.5,8 L 18.5,20.5 L 6,20.5 Z M 14,3.5 L 14,8 L 18.5,8 M 9,12.5 L 15.5,12.5 M 9,16 L 15.5,16"),
            new Def("download", "İndirilenler", "M 12,4 L 12,15.5 M 7.5,11.5 L 12,16 L 16.5,11.5 M 4.5,17.5 L 4.5,19.5 L 19.5,19.5 L 19.5,17.5"),
            new Def("star",     "Favoriler",    "M 12,3.5 L 14.6,8.8 L 20.5,9.6 L 16.2,13.7 L 17.2,19.5 L 12,16.7 L 6.8,19.5 L 7.8,13.7 L 3.5,9.6 L 9.4,8.8 Z"),
            new Def("tools",    "Araçlar",      "M 4,7 L 20,7 M 4,12 L 20,12 M 4,17 L 20,17 M 9,5 L 9,9 M 15,10 L 15,14 M 10,15 L 10,19"),
            new Def("globe",    "İnternet",     "M 12,3.5 A 8.5,8.5 0 1 0 12.01,3.5 Z M 3.5,12 L 20.5,12 M 12,3.5 C 14.8,6.5 14.8,17.5 12,20.5 M 12,3.5 C 9.2,6.5 9.2,17.5 12,20.5")
        };

        public static string GetData(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) key = "folder";
            for (int i = 0; i < All.Length; i++)
                if (string.Equals(All[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return All[i].Data;
            return All[1].Data;
        }

        public static Geometry GetGeometry(string key)
        {
            string data = GetData(key);
            if (string.IsNullOrEmpty(data)) return null;
            try
            {
                var g = Geometry.Parse(data);
                if (g.CanFreeze) g.Freeze();
                return g;
            }
            catch { return null; }
        }

        public static UIElement CreateIconElement(string key, Brush stroke, double size = 14)
        {
            var g = GetGeometry(key);
            if (g == null)
            {
                // "Yok" için sade çizgi simgesi
                var dash = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 5,19 L 19,5"),
                    Stroke = stroke,
                    StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                var c0 = new Canvas { Width = 24, Height = 24 };
                c0.Children.Add(dash);
                return new Viewbox { Width = size, Height = size, Child = c0 };
            }
            var p = new System.Windows.Shapes.Path
            {
                Data = g,
                Stroke = stroke,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            var c = new Canvas { Width = 24, Height = 24 };
            c.Children.Add(p);
            return new Viewbox { Width = size, Height = size, Child = c };
        }
    }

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

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string cls, string title);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;  // Alt+Tab'da görünmesin
        private const int WS_EX_NOACTIVATE = 0x08000000;  // öne gelip odağı çalmasın
        private const uint GW_HWNDPREV = 3;
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly uint _currentPid = (uint)Process.GetCurrentProcess().Id;

        /// <summary>
        /// SHELLDLL_DefView'ı barındıran gerçek masaüstü penceresini (Progman veya WorkerW) bulur.
        /// </summary>
        private static IntPtr _hostCache;
        private static DateTime _hostCacheAt;

        public static void InvalidateDesktopCaches()
        {
            _hostCache = IntPtr.Zero;
            _deskCache = IntPtr.Zero;
            lock (_slotLock) _slotCache.Clear();
        }

        public static IntPtr FindDesktopHost()
        {
            // Explorer yeniden başlamadıkça bu pencere değişmez; her çağrıda
            // FindWindowEx ile aramak (saniyede onlarca kez) gereksizdi.
            if (_hostCache != IntPtr.Zero &&
                (DateTime.UtcNow - _hostCacheAt).TotalMilliseconds < 2000 &&
                IsWindow(_hostCache))
                return _hostCache;
            try
            {
                IntPtr progman = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null);
                if (progman != IntPtr.Zero &&
                    FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                    return Remember(progman);

                IntPtr worker = IntPtr.Zero;
                int guard = 0;
                while (guard++ < 250)
                {
                    worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null);
                    if (worker == IntPtr.Zero) break;
                    if (FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                        return Remember(worker);
                }
                return Remember(progman);
            }
            catch { return IntPtr.Zero; }
        }

        private static IntPtr Remember(IntPtr host)
        {
            _hostCache = host;
            _hostCacheAt = DateTime.UtcNow;
            return host;
        }

        /// <summary>
        /// Pencerenin tam masaüstünün ÜSTÜNDE ve tüm diğer uygulamaların (tarayıcı vb.)
        /// ALTINDA kalması için gereken SetWindowPos(hWndInsertAfter) hedefini hesaplar.
        /// alreadyInSlot == true ise pencere zaten doğru katmandadır (dokunulmaz).
        /// </summary>
        private static readonly object _slotLock = new object();
        private static readonly Dictionary<IntPtr, SlotInfo> _slotCache = new Dictionary<IntPtr, SlotInfo>();

        private struct SlotInfo
        {
            public DateTime At;
            public IntPtr InsertAfter;
            public bool AlreadyInSlot;
        }

        /// <summary>
        /// Taramanın sonucunu kısa süre saklar. Bu fonksiyon hem 2.5 sn'lik
        /// bekçiden hem de WM_WINDOWPOSCHANGING'den çağrılıyor; bekçinin kendi
        /// SetWindowPos çağrısı da WM_WINDOWPOSCHANGING doğurduğu için aynı
        /// tarama arka arkaya iki kez yapılıyordu. Boyutlandırma sırasında ise
        /// her fare hareketinde yeniden taranıyordu. Mantık aynı, yalnız tekrar
        /// eden taramalar atlanıyor.
        /// </summary>
        public static IntPtr GetDesktopInsertAfter(IntPtr hwnd, out bool alreadyInSlot)
        {
            var now = DateTime.UtcNow;
            lock (_slotLock)
            {
                SlotInfo hit;
                if (_slotCache.TryGetValue(hwnd, out hit) &&
                    (now - hit.At).TotalMilliseconds < 300)
                {
                    alreadyInSlot = hit.AlreadyInSlot;
                    return hit.InsertAfter;
                }
                if (_slotCache.Count > 64) _slotCache.Clear();
            }
            bool slot;
            IntPtr res = ComputeDesktopInsertAfter(hwnd, out slot);
            lock (_slotLock)
                _slotCache[hwnd] = new SlotInfo { At = now, InsertAfter = res, AlreadyInSlot = slot };
            alreadyInSlot = slot;
            return res;
        }

        /// <summary>
        /// Pencere listesini BİR kez tarar: hem SetWindowPos hedefini, hem de
        /// kendi pencerelerimizden hangilerinin zaten doğru katmanda olduğunu
        /// döndürür. Eskiden aynı tarama her çit için ayrı ayrı yapılıyordu.
        /// Mantık ComputeDesktopInsertAfter ile birebir aynı.
        /// </summary>
        public static IntPtr ScanDesktopSlot(out List<IntPtr> inSlot)
        {
            var mine = new List<IntPtr>();
            inSlot = mine;
            IntPtr target = HWND_NOTOPMOST;
            try
            {
                IntPtr desk = FindDesktopHost();
                if (desk == IntPtr.Zero) return HWND_BOTTOM;

                IntPtr cur = GetWindow(desk, GW_HWNDPREV);
                var sb = new System.Text.StringBuilder(64);
                int guard = 0;
                while (cur != IntPtr.Zero && guard++ < 3000)
                {
                    uint pid;
                    GetWindowThreadProcessId(cur, out pid);
                    if (pid == _currentPid)
                    {
                        mine.Add(cur);
                        cur = GetWindow(cur, GW_HWNDPREV);
                        continue;
                    }

                    int ex = GetWindowLong(cur, GWL_EXSTYLE);
                    if ((ex & WS_EX_TOPMOST) != 0) { target = HWND_NOTOPMOST; break; }

                    sb.Length = 0;
                    GetClassName(cur, sb, sb.Capacity);
                    if (IsDesktopClass(sb.ToString()))
                    {
                        // Üstünde masaüstü penceresi olan kendi pencerelerimiz
                        // aslında masaüstünün ALTINDA kalmış: yerinde sayılmaz.
                        mine.Clear();
                        cur = GetWindow(cur, GW_HWNDPREV);
                        continue;
                    }

                    target = cur;   // en alttaki yabancı normal pencere
                    break;
                }
            }
            catch { return HWND_BOTTOM; }

            // Taze sonucu per-hwnd önbelleğe de yaz: hemen ardından gelen
            // WM_WINDOWPOSCHANGING aynı taramayı tekrarlamasın.
            var now = DateTime.UtcNow;
            lock (_slotLock)
            {
                foreach (var h in mine)
                    _slotCache[h] = new SlotInfo { At = now, InsertAfter = target, AlreadyInSlot = true };
            }
            return target;
        }

        public static void PlaceAt(IntPtr hwnd, IntPtr insertAfter)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return;
                SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        private static IntPtr ComputeDesktopInsertAfter(IntPtr hwnd, out bool alreadyInSlot)
        {
            alreadyInSlot = false;
            try
            {
                IntPtr desk = FindDesktopHost();
                if (desk == IntPtr.Zero) return HWND_BOTTOM;

                IntPtr cur = GetWindow(desk, GW_HWNDPREV);
                var sb = new System.Text.StringBuilder(64);
                int guard = 0;
                while (cur != IntPtr.Zero && guard++ < 3000)
                {
                    if (cur == hwnd)
                    {
                        alreadyInSlot = true;
                        cur = GetWindow(cur, GW_HWNDPREV);
                        continue;
                    }

                    uint pid;
                    GetWindowThreadProcessId(cur, out pid);
                    if (pid == _currentPid)
                    {
                        cur = GetWindow(cur, GW_HWNDPREV);
                        continue;
                    }

                    int ex = GetWindowLong(cur, GWL_EXSTYLE);
                    if ((ex & WS_EX_TOPMOST) != 0)
                        return HWND_NOTOPMOST;

                    sb.Length = 0;
                    GetClassName(cur, sb, sb.Capacity);
                    if (IsDesktopClass(sb.ToString()))
                    {
                        alreadyInSlot = false;
                        cur = GetWindow(cur, GW_HWNDPREV);
                        continue;
                    }

                    // İlk yabancı normal pencere (en alttaki açık uygulama) bulundu:
                    // hwnd bunun hemen ALTINA yerleştiğinde tüm uygulamaların altında,
                    // masaüstünün ise hemen üstünde kalır.
                    return cur;
                }
                return HWND_NOTOPMOST;
            }
            catch { return HWND_BOTTOM; }
        }

        public static void MakeDesktopWidget(IntPtr hwnd)
        {
            try
            {
                // TOOLWINDOW: Alt+Tab'da görünmez.
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
                PlaceAboveDesktop(hwnd);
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

            // Buzlu camı doğrudan kendi bulanık duvar kâğıdı katmanımız (WallLayer)
            // çizdiği için DWM ACCENT_ENABLE_ACRYLICBLURBEHIND çağrılmaz: Windows 11'de
            // Acrylic sürükleme sırasında takılmaya ve DWM kompozisyonunun anlık siyaha/opaka
            // düşmesine yol açıyor. Yalnızca DWM yuvarlak köşe ve koyu tema uygulanır.
            int accentUsed = 0;
            glass = true;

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

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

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

        [StructLayout(LayoutKind.Sequential)]
        private struct GUIRECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public GUIRECT rcCaret;
        }

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        private const uint GUI_INMENUMODE = 0x00000004;
        private const uint GUI_POPUPMENUMODE = 0x00000010;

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

        /// <summary>
        /// Masaüstü ön planda mı VE kullanıcı o an dosya/klasör yeniden adlandırmıyor,
        /// bir metin kutusuna yazmıyor veya sağ tık menüsünde değil mi?
        /// </summary>
        public static bool IsDesktopReadyForTypeSearch()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                var sb = new System.Text.StringBuilder(64);
                GetClassName(fg, sb, sb.Capacity);
                if (!IsDesktopClass(sb.ToString())) return false;

                // 1. Ön plandaki iş parçacığının odak/imleç/menü durumunu kontrol et (bloklamaz)
                uint pid;
                uint tid = GetWindowThreadProcessId(fg, out pid);
                if (tid != 0)
                {
                    var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
                    if (GetGUIThreadInfo(tid, ref gti))
                    {
                        if (gti.hwndCaret != IntPtr.Zero) return false;
                        if ((gti.flags & (GUI_INMENUMODE | GUI_POPUPMENUMODE)) != 0) return false;

                        if (gti.hwndFocus != IntPtr.Zero)
                        {
                            sb.Length = 0;
                            GetClassName(gti.hwndFocus, sb, sb.Capacity);
                            string fcls = sb.ToString();
                            if (fcls.IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0
                                || fcls.IndexOf("TextBox", StringComparison.OrdinalIgnoreCase) >= 0)
                                return false;
                        }
                    }
                }

                // 2. Masaüstü SysListView32 içinde aktif bir "Edit" (yeniden adlandırma) kontrolü var mı?
                if (HasDesktopInlineEdit(fg)) return false;
                IntPtr host = FindDesktopHost();
                if (host != IntPtr.Zero && host != fg && HasDesktopInlineEdit(host)) return false;

                return true;
            }
            catch { return false; }
        }

        private static bool HasDesktopInlineEdit(IntPtr desktopWindow)
        {
            IntPtr defView = FindWindowEx(desktopWindow, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero) return false;
            IntPtr listView = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
            if (listView == IntPtr.Zero) return false;
            IntPtr edit = FindWindowEx(listView, IntPtr.Zero, "Edit", null);
            return edit != IntPtr.Zero && IsWindowVisible(edit);
        }

        /// <summary>
        /// Pencereyi tam masaüstünün üstüne ve tüm açık uygulamaların altına yerleştirir.
        /// Zaten doğru katmandaysa SetWindowPos çağırmaz (titreme/kaybolma olmaz).
        /// </summary>
        public static void PlaceAboveDesktop(IntPtr hwnd)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return;
                bool alreadyInSlot;
                IntPtr insertAfter = GetDesktopInsertAfter(hwnd, out alreadyInSlot);
                if (alreadyInSlot) return;
                SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0,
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

        // ---- Geri Dönüşüm Kutusu (Shell CLSID + Sürükle-Bırak + Boşaltma) ----
        public const string RecycleBinClsid = "{645FF040-5081-101B-9F08-00AA002F954E}";
        public const string RecycleBinFolderName = "Geri Dönüşüm Kutusu.{645FF040-5081-101B-9F08-00AA002F954E}";

        [DllImport("shell32.dll")]
        private static extern int SHGetFolderLocation(IntPtr hwndOwner, int nFolder, IntPtr hToken, uint dwReserved, out IntPtr ppidl);
        [DllImport("shell32.dll")]
        private static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);
        [DllImport("shell32.dll")]
        private static extern bool ILIsEqual(IntPtr pidl1, IntPtr pidl2);
        [DllImport("shell32.dll")]
        private static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        public static bool IsRecycleBinEntry(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return name != null && name.EndsWith("." + RecycleBinClsid, StringComparison.OrdinalIgnoreCase);
        }

        public static string DisplayItemName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            if (IsRecycleBinEntry(path)) return "Geri Dönüşüm Kutusu";
            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(name)) return path;
            int dotBrace = name.IndexOf(".{", StringComparison.Ordinal);
            if (dotBrace > 0 && name.EndsWith("}", StringComparison.Ordinal))
                return name.Substring(0, dotBrace);
            return name;
        }

        public static bool IsRecycleBinDrop(IDataObject data)
        {
            if (data == null) return false;
            try
            {
                if (!data.GetDataPresent("Shell IDList Array")) return false;
                var ms = data.GetData("Shell IDList Array") as MemoryStream;
                if (ms == null || ms.Length < 12) return false;
                byte[] buf = ms.ToArray();
                uint cidl = BitConverter.ToUInt32(buf, 0);
                if (cidl == 0 || buf.Length < 8 + cidl * 4) return false;
                uint parentOff = BitConverter.ToUInt32(buf, 4);
                if (parentOff >= buf.Length) return false;

                IntPtr binPidl = IntPtr.Zero;
                if (SHGetFolderLocation(IntPtr.Zero, 0x000A, IntPtr.Zero, 0, out binPidl) != 0 || binPidl == IntPtr.Zero)
                    return false;

                var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
                try
                {
                    IntPtr basePtr = handle.AddrOfPinnedObject();
                    IntPtr parentPtr = IntPtr.Add(basePtr, (int)parentOff);
                    for (uint i = 0; i < cidl; i++)
                    {
                        uint itemOff = BitConverter.ToUInt32(buf, (int)(8 + i * 4));
                        if (itemOff >= buf.Length) continue;
                        IntPtr itemPtr = IntPtr.Add(basePtr, (int)itemOff);
                        IntPtr fullPidl = ILCombine(parentPtr, itemPtr);
                        if (fullPidl != IntPtr.Zero)
                        {
                            try
                            {
                                if (ILIsEqual(fullPidl, binPidl)) return true;
                            }
                            finally { ILFree(fullPidl); }
                        }
                    }
                }
                finally
                {
                    handle.Free();
                    ILFree(binPidl);
                }
            }
            catch { }
            return false;
        }

        public static void SetDesktopRecycleBinHidden(bool hidden)
        {
            try
            {
                int val = hidden ? 1 : 0;
                string[] subkeys =
                {
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel",
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\ClassicStartMenu"
                };
                foreach (var sk in subkeys)
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(sk))
                    {
                        if (key != null) key.SetValue(RecycleBinClsid, val, RegistryValueKind.DWord);
                    }
                }
                SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);
                IntPtr host = FindDesktopHost();
                if (host != IntPtr.Zero)
                {
                    IntPtr defView = FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (defView != IntPtr.Zero)
                        PostMessage(defView, 0x0111, (IntPtr)0x7103, IntPtr.Zero);
                }
            }
            catch { }
        }

        public static void EmptyRecycleBin(IntPtr hwnd)
        {
            try
            {
                SHEmptyRecycleBin(hwnd, null, 0);
                ClearIconCache();
            }
            catch { }
        }

        public static bool SendToRecycleBin(params string[] paths)
        {
            if (paths == null || paths.Length == 0) return false;
            try
            {
                var list = new List<string>();
                foreach (var p in paths)
                    if (!string.IsNullOrWhiteSpace(p) && !IsRecycleBinEntry(p)) list.Add(p);
                if (list.Count == 0) return false;
                string from = string.Join("\0", list.ToArray()) + "\0\0";
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = 0x0003, // FO_DELETE
                    pFrom = from,
                    fFlags = 0x0040 | 0x0010 // FOF_ALLOWUNDO | FOF_NOCONFIRMATION
                };
                int res = SHFileOperation(ref op);
                ClearIconCache();
                return res == 0 && op.fAnyOperationsAborted == 0;
            }
            catch { return false; }
        }

        // OneDrive / iCloud / Dropbox / Google Drive "Yalnızca Çevrimiçi" (Files On-Demand) kontrolü
        private const uint FILE_ATTRIBUTE_OFFLINE = 0x00001000;
        private const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x00040000;
        private const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x00400000;

        public static bool IsCloudPlaceholder(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                uint attrs = (uint)File.GetAttributes(path);
                return (attrs & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS)) != 0;
            }
            catch { return false; }
        }

        public static bool ShellMoveOrCopy(string src, string dst, bool copyOnly)
        {
            if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dst)) return false;
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = copyOnly ? 0x0002u : 0x0001u, // FO_COPY / FO_MOVE
                    pFrom = src + "\0\0",
                    pTo = dst + "\0\0",
                    fFlags = 0x0040 | 0x0010 | 0x0200 | 0x0400 // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOCONFIRMMKDIR | FOF_NOERRORUI
                };
                int res = SHFileOperation(ref op);
                return res == 0 && op.fAnyOperationsAborted == 0 && (File.Exists(dst) || Directory.Exists(dst));
            }
            catch { return false; }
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
            w.Foreground = Brushes.White;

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

            System.Windows.Documents.TextElement.SetForeground(root, Brushes.White);
            System.Windows.Documents.TextElement.SetFontSize(root, 13);
            root.Child = grid;
            w.Content = root;

            // Sistem kapatma düğmesi yok: Esc her zaman kapatabilsin.
            w.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) w.Close(); };
            w.Loaded += (s, e) =>
            {
                try
                {
                    var tt = new TranslateTransform(0, 6);
                    root.RenderTransform = tt;
                    var op = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(140)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    op.Completed += (s2, e2) => { root.BeginAnimation(UIElement.OpacityProperty, null); root.Opacity = 1.0; };
                    var sl = new DoubleAnimation(6.0, 0.0, new Duration(TimeSpan.FromMilliseconds(150)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    sl.Completed += (s2, e2) => { tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = 0; };
                    root.BeginAnimation(UIElement.OpacityProperty, op);
                    tt.BeginAnimation(TranslateTransform.YProperty, sl);
                }
                catch { }
            };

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

                    // Zemin: çitlerle aynı bulanık duvar kâğıdı (SizeToContent.Height ile NaN güvenli).
                    Action refreshBg = () =>
                    {
                        var img = App.BlurredWallpaper;
                        if (img == null)
                        {
                            root.Background = new SolidColorBrush(Color.FromRgb(0x12, 0x16, 0x1E));
                            return;
                        }
                        double k = App.WallScale > 0 ? App.WallScale : 1.0;
                        double lx = double.IsNaN(w.Left) ? 0 : w.Left;
                        double ty = double.IsNaN(w.Top) ? 0 : w.Top;
                        double rw = w.ActualWidth > 1 ? w.ActualWidth : (double.IsNaN(w.Width) ? 400 : w.Width);
                        double rh = w.ActualHeight > 1 ? w.ActualHeight : (double.IsNaN(w.Height) ? 220 : w.Height);
                        var vb = new Rect((lx - App.WallLeft) * k, (ty - App.WallTop) * k,
                                          Math.Max(1, rw * k), Math.Max(1, rh * k));
                        var ib = root.Background as ImageBrush;
                        if (ib == null || !ReferenceEquals(ib.ImageSource, img))
                        {
                            root.Background = new ImageBrush(img)
                            {
                                Stretch = Stretch.Fill,
                                ViewboxUnits = BrushMappingMode.Absolute,
                                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                                Viewport = new Rect(0, 0, 1, 1),
                                Viewbox = vb
                            };
                        }
                        else ib.Viewbox = vb;
                    };
                    refreshBg();
                    w.SizeChanged += (s2, e2) => refreshBg();
                    w.LocationChanged += (s2, e2) => refreshBg();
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
                Width = 410,
                SizeToContent = SizeToContent.Height,
                MinHeight = 195,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow
            };

            var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 16) };
            panel.Children.Add(new TextBlock
            {
                Text = prompt,
                Foreground = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)),
                FontSize = 13.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            var tb = new TextBox { Text = def ?? "" };
            panel.Children.Add(tb);

            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0)
            };
            var ok = new Button { Content = "Tamam", MinWidth = 88, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var cancel = new Button { Content = "İptal", MinWidth = 88, Padding = new Thickness(14, 6, 14, 6), IsCancel = true };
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

            var miniHeaderRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 10, 0)
            };
            var miniIconHost = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var miniTitle = new TextBlock
            {
                Text = string.IsNullOrEmpty(d.Title) ? "Masaüstü Çiti" : d.Title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            miniHeaderRow.Children.Add(miniIconHost);
            miniHeaderRow.Children.Add(miniTitle);
            Grid.SetRow(miniHeaderRow, 0);
            miniGrid.Children.Add(miniHeaderRow);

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

            // Çite özel üst vurgu rengi seçici
            colorStack.Children.Add(new TextBlock
            {
                Text = "Üst vurgu rengi",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xD4, 0xE2, 0xE8, 0xF0)),
                Margin = new Thickness(0, 2, 0, 5)
            });
            var accentRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            string[] accentHexes = { "#38BDF8", "#34D399", "#A78BFA", "#F59E0B", "#FB7185", "#E2E8F0" };
            string[] accentNames = { "Elektrik Mavisi", "Zümrüt", "Mor", "Kehribar", "Mercan", "Buz Beyazı" };
            Action updateAccentPreview = () =>
            {
                Color ac = Color.FromRgb(0x38, 0xBD, 0xF8);
                try { if (!string.IsNullOrWhiteSpace(d.AccentHex)) ac = (Color)ColorConverter.ConvertFromString(d.AccentHex); } catch { }
                var lg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
                lg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, ac.R, ac.G, ac.B), 0.0));
                lg.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, ac.R, ac.G, ac.B), 0.5));
                lg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, ac.R, ac.G, ac.B), 1.0));
                miniGlow.Background = lg;

                string ik = string.IsNullOrWhiteSpace(d.IconKey) ? "folder" : d.IconKey;
                if (ik == "none")
                {
                    miniIconHost.Visibility = Visibility.Collapsed;
                }
                else
                {
                    miniIconHost.Visibility = Visibility.Visible;
                    miniIconHost.Background = new SolidColorBrush(Color.FromArgb(0x2E, ac.R, ac.G, ac.B));
                    miniIconHost.Child = FenceIcons.CreateIconElement(ik, new SolidColorBrush(ac), 10);
                }
            };
            updateAccentPreview();
            for (int ai = 0; ai < accentHexes.Length; ai++)
            {
                string hx = accentHexes[ai];
                var acBtn = new Button
                {
                    Width = 28,
                    Height = 28,
                    MinHeight = 28,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 8, 0),
                    ToolTip = accentNames[ai],
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hx))
                };
                acBtn.Click += (s, e) =>
                {
                    d.AccentHex = hx;
                    updateAccentPreview();
                    apply();
                };
                accentRow.Children.Add(acBtn);
            }
            colorStack.Children.Add(accentRow);

            // Çit başlık simgesi seçici (vektör çizim, emoji yok)
            colorStack.Children.Add(new TextBlock
            {
                Text = "Çit Simgesi",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xD4, 0xE2, 0xE8, 0xF0)),
                Margin = new Thickness(0, 2, 0, 6)
            });
            var iconGrid = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            var iconBtns = new List<Button>();
            Action refreshIconSelection = () =>
            {
                string curKey = string.IsNullOrWhiteSpace(d.IconKey) ? "folder" : d.IconKey;
                for (int j = 0; j < iconBtns.Count; j++)
                {
                    bool sel = string.Equals((string)iconBtns[j].Tag, curKey, StringComparison.OrdinalIgnoreCase);
                    iconBtns[j].BorderBrush = sel
                        ? new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8))
                        : new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
                    iconBtns[j].Background = sel
                        ? new SolidColorBrush(Color.FromArgb(0x30, 0x38, 0xBD, 0xF8))
                        : new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                }
            };
            for (int ii = 0; ii < FenceIcons.All.Length; ii++)
            {
                var def = FenceIcons.All[ii];
                var ib = new Button
                {
                    Width = 36,
                    Height = 36,
                    MinHeight = 36,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 6, 6),
                    Tag = def.Key,
                    ToolTip = def.Label,
                    BorderThickness = new Thickness(1),
                    Content = FenceIcons.CreateIconElement(
                        def.Key,
                        new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)),
                        18)
                };
                ib.Click += (s, e) =>
                {
                    d.IconKey = def.Key;
                    refreshIconSelection();
                    updateAccentPreview();
                    apply();
                };
                iconBtns.Add(ib);
                iconGrid.Children.Add(ib);
            }
            refreshIconSelection();
            colorStack.Children.Add(iconGrid);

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
                Margin = new Thickness(0, 2, 0, 8)
            };
            viewStack.Children.Add(listChk);
            var filterChk = new CheckBox
            {
                Content = "Çit içi hızlı filtre çubuğunu göster",
                IsChecked = d.ShowFilter,
                Margin = new Thickness(0, 0, 0, 10)
            };
            viewStack.Children.Add(filterChk);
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
                     + "Ctrl + Alt + H  →  Tüm çitleri gizle / göster\n"
                     + "\nÇitin içinde:\n"
                     + "Ctrl + tık  →  öğeyi seçime ekle / çıkar\n"
                     + "Shift + tık  →  aradaki tüm öğeleri seç\n"
                     + "Boş alanda sürükle  →  kement ile seç\n"
                     + "Ctrl + A  →  tümünü seç     Esc  →  seçimi bırak\n"
                     + "F2  →  yeniden adlandır     Enter  →  aç\n"
                     + "Delete  →  geri dönüşüm kutusu     Shift + Delete  →  diskten sil\n"
                     + "Ctrl + C / Ctrl + X / Ctrl + V  →  kopyala / kes / yapıştır",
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
                d.ShowFilter = filterChk.IsChecked == true;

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
            filterChk.Checked += (s, e) => update();
            filterChk.Unchecked += (s, e) => update();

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
                Width = 490,
                SizeToContent = SizeToContent.Height,
                MinHeight = 460,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                Topmost = true,
                Owner = owner
            };

            var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 16) };
            panel.Children.Add(new TextBlock
            {
                Text = "Masaüstüne YENİ düşen dosyalar, uzantısına göre seçtiğin çite otomatik taşınır.",
                Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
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
            var extBox = new TextBox { Width = 72, Text = ".png", ToolTip = "Uzantı (örn .png) — boş bırakılabilir", VerticalAlignment = VerticalAlignment.Center };
            var patBox = new TextBox { Width = 96, Text = "", ToolTip = "Ad kalıbı (örn ekran*) — boş bırakılabilir", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var fenceCombo = new ComboBox { Width = 172, Margin = new Thickness(6, 0, 0, 0) };
            foreach (var f in app.Config.Fences)
                if (string.IsNullOrEmpty(f.PortalPath))
                    fenceCombo.Items.Add(new ComboBoxItem { Content = f.Title, Tag = f.Id });
            if (fenceCombo.Items.Count > 0) fenceCombo.SelectedIndex = 0;

            var add = new Button { Content = "Ekle", MinWidth = 74, Margin = new Thickness(6, 0, 0, 0) };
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
                Title = "Düzen Yedekleri",
                Width = 430,
                SizeToContent = SizeToContent.Height,
                MinHeight = 390,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                Topmost = true
            };
            var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 16) };
            panel.Children.Add(new TextBlock
            {
                Text = "Masaüstü düzeninin fotoğrafını al; bir şey bozulursa geri yükle. "
                     + "\"oto-\" ile başlayanlar, ekran düzenin değiştiğinde kendiliğinden alınır (son 5 tanesi tutulur).",
                Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var list = new ListBox { Height = 160 };
            Action refresh = () =>
            {
                list.Items.Clear();
                foreach (var n in app.GetSnapshots()) list.Items.Add(n);
            };
            refresh();
            panel.Children.Add(list);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var nameBox = new TextBox { Width = 230, Text = "düzen1", VerticalAlignment = VerticalAlignment.Center };
            var save = new Button { Content = "Kaydet", MinWidth = 92, Margin = new Thickness(8, 0, 0, 0) };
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
            var restore = new Button { Content = "Geri Yükle", MinWidth = 112 };
            restore.Click += (s, e) =>
            {
                if (list.SelectedItem != null)
                {
                    app.RestoreSnapshot((string)list.SelectedItem);
                    w.Close();
                }
            };
            var del = new Button { Content = "Sil", MinWidth = 78, Margin = new Thickness(8, 0, 0, 0) };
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
                MinWidth = 88,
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
    //  HIZLI ARAMA ÇUBUĞU (SPOTLIGHT — Ctrl + Alt + Space & Masaüstünde Yaz-Bul)
    // =====================================================================
    internal static class QuickSearchDialog
    {
        private class SearchEntry
        {
            public string Name;
            public string FullPath;
            public string DisplayPath;
            public string FenceTitle;
            public bool IsDir;
            public int Page;
        }

        private static Window _open;
        public static bool IsOpen { get { return _open != null; } }

        private static string FoldTurkish(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.ToLowerInvariant()
                .Replace('ı', 'i').Replace('İ', 'i')
                .Replace('ğ', 'g').Replace('ü', 'u')
                .Replace('ş', 's').Replace('ö', 'o').Replace('ç', 'c');
        }

        public static void Show(App app, string initialQuery = "")
        {
            if (_open != null)
            {
                try { _open.Activate(); } catch { }
                return;
            }

            // Dizin artık düzenli aralıklarla değil, yalnızca burada tazeleniyor.
            app.EnsureSearchIndexFresh();

            // Önce arka plandaki derin ağ/portal dizinini al; boşsa anında 1. seviyeyi tara.
            var indexed = app.GetSearchIndexSnapshot();
            var all = new List<SearchEntry>(indexed.Count + 64);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var x in indexed)
            {
                if (seen.Add(x.FullPath))
                    all.Add(new SearchEntry
                    {
                        Name = x.Name,
                        FullPath = x.FullPath,
                        DisplayPath = x.DisplayPath,
                        FenceTitle = x.FenceTitle,
                        IsDir = x.IsDir,
                        Page = x.Page
                    });
            }

            // Yerel çitlerdeki yeni eklenmiş öğeler de anında görünsün
            foreach (var f in app.Config.Fences)
            {
                if (!string.IsNullOrEmpty(f.PortalPath)) continue;
                string dir = app.StorePathFor(f);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var d in Directory.GetDirectories(dir))
                        if (seen.Add(d))
                            all.Add(new SearchEntry { Name = Path.GetFileName(d), FullPath = d, DisplayPath = f.Title, FenceTitle = f.Title, IsDir = true, Page = f.Page });
                    foreach (var file in Directory.GetFiles(dir))
                        if (seen.Add(file))
                            all.Add(new SearchEntry { Name = Path.GetFileName(file), FullPath = file, DisplayPath = f.Title, FenceTitle = f.Title, IsDir = false, Page = f.Page });
                }
                catch { }
            }

            var w = new Window
            {
                Title = "Çitlerde ve Ağ Paylaşımlarında Ara",
                Width = 600,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 520,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = false,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            w.Left = Math.Max(20, (SystemParameters.PrimaryScreenWidth - w.Width) / 2);
            w.Top = Math.Max(60, SystemParameters.PrimaryScreenHeight * 0.20);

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
            outer.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF6, 0x0D, 0x12, 0x1B)),
                IsHitTestVisible = false
            });
            outer.Children.Add(new Border
            {
                Height = 2,
                Margin = new Thickness(24, 0, 24, 0),
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Background = Application.Current.TryFindResource("PeekTopEdgeBrush") as Brush
            });

            var body = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };

            var searchBar = new Grid { Height = 42 };
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var mag = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,1.5 A 4.5,4.5 0 1 0 6.01,1.5 Z M 9.5,9.5 L 13,13"),
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                Stroke = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
                StrokeThickness = 1.8,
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
                Text = "Firma, dönem veya dosya ara… (ör. eska 2026)",
                Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xCB, 0xD5, 0xE1)),
                FontSize = 15,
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
                FontSize = 15.5,
                Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            inputGrid.Children.Add(placeholder);
            inputGrid.Children.Add(queryBox);
            Grid.SetColumn(inputGrid, 1);
            searchBar.Children.Add(inputGrid);

            var shortcutPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x22, 0x38, 0xBD, 0xF8)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x38, 0xBD, 0xF8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "Çit + Ağ",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)),
                    FontSize = 11.5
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
            ScrollViewer.SetHorizontalScrollBarVisibility(resultsList, ScrollBarVisibility.Disabled);
            body.Children.Add(resultsList);

            var emptyHint = new TextBlock
            {
                Text = "Eşleşen firma veya dosya bulunamadı",
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xE2, 0xE8, 0xF0)),
                FontSize = 13,
                Margin = new Thickness(4, 6, 4, 4),
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(emptyHint);

            var footerHint = new TextBlock
            {
                Text = "Enter: Aç · Ctrl+Enter: Klasörü Gezginde Aç · Esc: Kapat",
                Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xCB, 0xD5, 0xE1)),
                FontSize = 11.5,
                Margin = new Thickness(2, 6, 2, 0)
            };
            body.Children.Add(footerHint);

            outer.Children.Add(body);
            root.Child = outer;
            w.Content = root;

            Action<SearchEntry, bool> launch = (entry, revealOnly) =>
            {
                if (entry == null) return;
                w.Close();
                try
                {
                    if (revealOnly)
                    {
                        if (entry.IsDir)
                            Process.Start(new ProcessStartInfo { FileName = entry.FullPath, UseShellExecute = true });
                        else
                            Process.Start("explorer.exe", "/select,\"" + entry.FullPath + "\"");
                    }
                    else
                    {
                        Process.Start(new ProcessStartInfo { FileName = entry.FullPath, UseShellExecute = true });
                    }
                }
                catch { }
            };

            var folderStroke = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            Action populate = () =>
            {
                string raw = (queryBox.Text ?? "").Trim();
                placeholder.Visibility = raw.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                resultsList.Items.Clear();

                string[] tokens = FoldTurkish(raw).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int shown = 0;

                foreach (var e in all)
                {
                    if (tokens.Length > 0)
                    {
                        string hay = FoldTurkish(e.Name + " " + e.DisplayPath + " " + e.FenceTitle);
                        bool ok = true;
                        for (int ti = 0; ti < tokens.Length; ti++)
                            if (hay.IndexOf(tokens[ti], StringComparison.Ordinal) < 0) { ok = false; break; }
                        if (!ok) continue;
                    }

                    var row = new Grid { Margin = new Thickness(2, 4, 2, 4) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    UIElement iconEl;
                    if (e.IsDir)
                    {
                        iconEl = FenceIcons.CreateIconElement("folder", folderStroke, 19);
                    }
                    else
                    {
                        var src = Native.GetIconSource(e.FullPath, 24);
                        iconEl = src != null
                            ? (UIElement)new System.Windows.Controls.Image { Source = src, Width = 22, Height = 22 }
                            : FenceIcons.CreateIconElement("docs", folderStroke, 18);
                    }
                    var iconHost = new Border { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center, Child = iconEl };
                    Grid.SetColumn(iconHost, 0);
                    row.Children.Add(iconHost);

                    var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
                    textCol.Children.Add(new TextBlock
                    {
                        Text = e.Name,
                        Foreground = Brushes.White,
                        FontSize = 13.5,
                        FontWeight = e.IsDir ? FontWeights.SemiBold : FontWeights.Normal,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    textCol.Children.Add(new TextBlock
                    {
                        Text = e.DisplayPath,
                        Foreground = new SolidColorBrush(Color.FromArgb(0xC4, 0xCB, 0xD5, 0xE1)),
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    Grid.SetColumn(textCol, 1);
                    row.Children.Add(textCol);

                    var badge = new Border
                    {
                        Background = new SolidColorBrush(e.IsDir ? Color.FromArgb(0x24, 0x38, 0xBD, 0xF8) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(6, 2, 6, 2),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = e.IsDir ? "Klasör" : "Dosya",
                            Foreground = new SolidColorBrush(e.IsDir ? Color.FromRgb(0x7D, 0xD3, 0xFC) : Color.FromArgb(0xDC, 0xE2, 0xE8, 0xF0)),
                            FontSize = 11.5
                        }
                    };
                    Grid.SetColumn(badge, 2);
                    row.Children.Add(badge);

                    var item = new ListBoxItem { Content = row, Tag = e };
                    item.MouseLeftButtonUp += (s, ev) => launch(e, false);
                    resultsList.Items.Add(item);

                    shown++;
                    if (shown >= 12) break;
                }

                divider.Visibility = (shown > 0 || raw.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
                resultsList.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
                emptyHint.Visibility = (shown == 0 && raw.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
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
                    bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                    launch(li.Tag as SearchEntry, ctrl);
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
                                               Math.Max(1, w.Width * k), Math.Max(1, 380 * k))
                        };
                    }
                    else root.Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x13, 0x1C));
                }
                catch { }
            };

            w.Deactivated += (s, e) => { try { w.Close(); } catch { } };
            w.Closed += (s, e) => { _open = null; };
            w.SizeChanged += (s, e) =>
            {
                try
                {
                    var ib = root.Background as ImageBrush;
                    if (ib != null && App.BlurredWallpaper != null)
                    {
                        double k = App.WallScale > 0 ? App.WallScale : 1.0;
                        ib.Viewbox = new Rect((w.Left - App.WallLeft) * k, (w.Top - App.WallTop) * k,
                                              Math.Max(1, w.ActualWidth * k), Math.Max(1, w.ActualHeight * k));
                    }
                }
                catch { }
            };
            w.Loaded += (s, e) =>
            {
                try
                {
                    var tt = new TranslateTransform(0, -10);
                    root.RenderTransform = tt;
                    var op = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(130)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    op.Completed += (s2, e2) => { root.BeginAnimation(UIElement.OpacityProperty, null); root.Opacity = 1.0; };
                    var sl = new DoubleAnimation(-10.0, 0.0, new Duration(TimeSpan.FromMilliseconds(150)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    sl.Completed += (s2, e2) => { tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = 0; };
                    root.BeginAnimation(UIElement.OpacityProperty, op);
                    tt.BeginAnimation(TranslateTransform.YProperty, sl);
                }
                catch { }
                if (!string.IsNullOrEmpty(initialQuery))
                {
                    queryBox.Text = initialQuery;
                    queryBox.CaretIndex = queryBox.Text.Length;
                }
                populate();
                queryBox.Focus();
            };

            _open = w;
            w.Show();
            w.Activate();
        }
    }

    // =====================================================================
    //  TUTANAK TAKİP & ŞABLONDAN TUTANAK OLUŞTURMA PANELİ
    // =====================================================================
    internal static class TutanakDialog
    {
        private static Window _open;

        private static string StatusText(int s)
        {
            if (s == 1) return "Eksik Evrak";
            if (s == 2) return "Tamamlandı";
            return "İnceleniyor";
        }

        private static Color StatusColor(int s)
        {
            if (s == 1) return Color.FromRgb(0xF8, 0x71, 0x71);
            if (s == 2) return Color.FromRgb(0x34, 0xD3, 0x99);
            return Color.FromRgb(0xFB, 0xBF, 0x24);
        }

        public static void Show(App app)
        {
            if (_open != null)
            {
                try { _open.Activate(); } catch { }
                return;
            }

            var w = new Window
            {
                Width = 600,
                Height = 520,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var tplRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var tplBtn = new Button
            {
                Content = "Şablon Seç…",
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(tplBtn, Dock.Right);
            var tplText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromArgb(0xE0, 0xE2, 0xE8, 0xF0)),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Action refreshTpl = () =>
            {
                tplText.Text = string.IsNullOrWhiteSpace(app.Config.TutanakTemplate)
                    ? "Tutanak şablonu seçilmedi (.docx / .xlsx)"
                    : "Şablon: " + Path.GetFileName(app.Config.TutanakTemplate);
            };
            refreshTpl();
            tplBtn.Click += (s, e) =>
            {
                var ofd = new OpenFileDialog
                {
                    Title = "Tutanak Şablonu Seç (.docx / .xlsx)",
                    Filter = "Tutanak Şablonları (*.docx;*.xlsx;*.doc;*.xls)|*.docx;*.xlsx;*.doc;*.xls|Tüm Dosyalar (*.*)|*.*"
                };
                if (ofd.ShowDialog() == true)
                {
                    app.Config.TutanakTemplate = ofd.FileName;
                    app.SaveConfig();
                    refreshTpl();
                }
            };
            tplRow.Children.Add(tplBtn);
            tplRow.Children.Add(tplText);
            Grid.SetRow(tplRow, 0);
            root.Children.Add(tplRow);

            var listPanel = new StackPanel();
            var scroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = listPanel
            };
            Grid.SetRow(scroller, 1);
            root.Children.Add(scroller);

            Action rebuild = null;
            rebuild = () =>
            {
                listPanel.Children.Clear();
                if (app.Config.Tutanaklar.Count == 0)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "Henüz takip edilen firma/dönem yok.\nBir portal çitindeki + düğmesiyle veya aşağıdaki 'Firma/Dönem Ekle' ile ekleyebilirsin.",
                        Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xE2, 0xE8, 0xF0)),
                        FontSize = 13,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(4, 18, 4, 18)
                    });
                    return;
                }

                foreach (var entry in app.Config.Tutanaklar.ToArray())
                {
                    var item = entry;
                    var card = new Border
                    {
                        Margin = new Thickness(0, 0, 0, 7),
                        Padding = new Thickness(12, 10, 12, 10),
                        CornerRadius = new CornerRadius(9),
                        Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                        BorderThickness = new Thickness(1)
                    };
                    var g = new Grid();
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                    info.Children.Add(new TextBlock
                    {
                        Text = item.Label,
                        Foreground = Brushes.White,
                        FontSize = 13.5,
                        FontWeight = FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    info.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrEmpty(item.Source) ? item.FolderPath : item.Source + " · " + item.FolderPath,
                        Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xCB, 0xD5, 0xE1)),
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    Grid.SetColumn(info, 0);
                    g.Children.Add(info);

                    Color sc = StatusColor(item.Status);
                    var statusBtn = new Button
                    {
                        Content = StatusText(item.Status),
                        FontSize = 12,
                        Padding = new Thickness(10, 4, 10, 4),
                        Margin = new Thickness(0, 0, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = new SolidColorBrush(Color.FromArgb(0x28, sc.R, sc.G, sc.B)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, sc.R, sc.G, sc.B)),
                        Foreground = new SolidColorBrush(sc),
                        ToolTip = "Durumu değiştirmek için tıkla"
                    };
                    statusBtn.Click += (s, e) =>
                    {
                        item.Status = (item.Status + 1) % 3;
                        app.SaveConfig();
                        rebuild();
                    };
                    Grid.SetColumn(statusBtn, 1);
                    g.Children.Add(statusBtn);

                    var openBtn = new Button
                    {
                        Width = 34,
                        Height = 34,
                        Padding = new Thickness(0),
                        Margin = new Thickness(0, 0, 5, 0),
                        ToolTip = "Klasörü aç",
                        Content = FenceIcons.CreateIconElement("folder", new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)), 17)
                    };
                    openBtn.Click += (s, e) =>
                    {
                        try { Process.Start(new ProcessStartInfo { FileName = item.FolderPath, UseShellExecute = true }); }
                        catch (Exception ex) { MessageBox.Show("Klasör açılamadı: " + ex.Message); }
                    };
                    Grid.SetColumn(openBtn, 2);
                    g.Children.Add(openBtn);

                    var createBtn = new Button
                    {
                        Width = 34,
                        Height = 34,
                        Padding = new Thickness(0),
                        Margin = new Thickness(0, 0, 5, 0),
                        ToolTip = "Şablondan bu klasöre tutanak oluştur ve aç",
                        Content = FenceIcons.CreateIconElement("docs", new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)), 17)
                    };
                    createBtn.Click += (s, e) =>
                    {
                        if (string.IsNullOrWhiteSpace(app.Config.TutanakTemplate) || !File.Exists(app.Config.TutanakTemplate))
                        {
                            MessageBox.Show("Önce üstteki 'Şablon Seç…' düğmesinden boş tutanak şablonunu (.docx / .xlsx) seç.", "Şablon Gerekli");
                            return;
                        }
                        try
                        {
                            string ext = Path.GetExtension(app.Config.TutanakTemplate);
                            string safeLabel = item.Label;
                            foreach (char c in Path.GetInvalidFileNameChars()) safeLabel = safeLabel.Replace(c, '_');
                            string dst = App.Unique(Path.Combine(item.FolderPath, safeLabel + "_Tutanak_" + DateTime.Now.ToString("yyyy-MM-dd") + ext), false);
                            File.Copy(app.Config.TutanakTemplate, dst, false);
                            Process.Start(new ProcessStartInfo { FileName = dst, UseShellExecute = true });
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show("Tutanak oluşturulamadı:\n" + ex.Message, "Hata");
                        }
                    };
                    Grid.SetColumn(createBtn, 3);
                    g.Children.Add(createBtn);

                    var delBtn = new Button
                    {
                        Width = 30,
                        Height = 34,
                        Padding = new Thickness(0),
                        Content = "×",
                        FontSize = 16,
                        ToolTip = "Listeden kaldır"
                    };
                    delBtn.Click += (s, e) =>
                    {
                        app.Config.Tutanaklar.Remove(item);
                        app.SaveConfig();
                        rebuild();
                    };
                    Grid.SetColumn(delBtn, 4);
                    g.Children.Add(delBtn);

                    card.Child = g;
                    listPanel.Children.Add(card);
                }
            };
            rebuild();

            var bottomRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var addBtn = new Button
            {
                Content = "+ Firma / Dönem Klasörü Ekle",
                Padding = new Thickness(12, 6, 12, 6),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0x38, 0xBD, 0xF8)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8))
            };
            addBtn.Click += (s, e) =>
            {
                string folder = PromptDialog.Show("Firma / dönem klasör yolu (yerel veya \\\\PC\\Paylasim\\...):", "Tutanak Takibe Ekle", "\\\\");
                if (string.IsNullOrWhiteSpace(folder) || folder.Trim() == "\\\\") return;
                folder = folder.Trim().TrimEnd('\\');
                string defName = Path.GetFileName(folder);
                string label = PromptDialog.Show("Görünen ad (örn. ESKA İnşaat · 2026-03):", "Firma / Dönem Adı", defName);
                if (string.IsNullOrWhiteSpace(label)) label = defName;
                string src = PromptDialog.Show("Kaynak bilgisayar / arkadaş adı (opsiyonel, örn. Ahmet PC):", "Kaynak", "");
                app.Config.Tutanaklar.Insert(0, new TutanakEntry
                {
                    Label = label.Trim(),
                    Source = (src ?? "").Trim(),
                    FolderPath = folder,
                    Status = 0
                });
                app.SaveConfig();
                rebuild();
            };
            var closeBtn = new Button { Content = "Kapat", Padding = new Thickness(14, 6, 14, 6) };
            closeBtn.Click += (s, e) => w.Close();
            DockPanel.SetDock(closeBtn, Dock.Right);
            bottomRow.Children.Add(closeBtn);
            bottomRow.Children.Add(addBtn);
            Grid.SetRow(bottomRow, 2);
            root.Children.Add(bottomRow);

            DialogChrome.Apply(w, "Tutanak Takip & Şablonlar", root);
            w.Closed += (s, e) => { _open = null; };
            _open = w;
            w.Show();
            w.Activate();
        }
    }

    // =====================================================================
    //  YÜZEN MASAÜSTÜ KOMUT ÇUBUĞU (DYNAMIC ISLAND KAPSÜL + YÜZEN CAM KÜRE)
    // =====================================================================
    internal sealed class PageSwitcherHud : Window
    {
        private readonly App _app;
        private readonly Grid _stage;
        private readonly Border _expandedShell;
        private readonly StackPanel _pagesPanel;
        private readonly StackPanel _pinPanel;
        private readonly Border _pinDivider;
        private readonly Grid _orbHost;
        private readonly Border _orbBody;
        private readonly System.Windows.Shapes.Ellipse _orbPulseRing;
        private readonly ScaleTransform _orbPulseScale;
        private readonly System.Windows.Shapes.Ellipse _orbCore;
        private readonly ScaleTransform _orbCoreScale;
        private readonly System.Windows.Shapes.Ellipse _orbRipple;
        private readonly ScaleTransform _orbRippleScale;
        private readonly ScaleTransform _expandedScale;
        private readonly DispatcherTimer _dragPageTimer;
        private readonly DispatcherTimer _peekOutTimer;
        private ContextMenu _activeMenu;
        private int _dragHoverPage = -1;
        private int _openMenuCount;
        private bool _isDragging;
        private bool _isExpanded = true;
        private bool _orbAnimRunning;
        private double _lastExpandedWidth = 340;
        private bool _allHiddenState;
        private const double ShadowMargin = 14.0;
        private const double ExpandedHeight = 44.0;
        private const double OrbSize = 40.0;
        private static readonly SolidColorBrush _fallbackBg = CreateFallbackBg();
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const int SWP_NOZORDER = 0x0004;

        private static SolidColorBrush CreateFallbackBg()
        {
            var b = new SolidColorBrush(Color.FromRgb(0x0E, 0x13, 0x1D));
            b.Freeze();
            return b;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd, hwndInsertAfter;
            public int x, y, cx, cy, flags;
        }

        public PageSwitcherHud(App app)
        {
            _app = app;
            Title = "Modern Fences — Komut Çubuğu";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            AllowDrop = true;

            _dragPageTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _dragPageTimer.Tick += (s, e) =>
            {
                _dragPageTimer.Stop();
                if (_dragHoverPage >= 0 && _dragHoverPage < _app.Config.PageCount && _dragHoverPage != _app.Config.CurrentPage)
                    _app.ShowPage(_dragHoverPage);
            };

            _peekOutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
            _peekOutTimer.Tick += (s, e) =>
            {
                _peekOutTimer.Stop();
                if (_app.Config.HudAutoPeek && !IsMouseOver && !_isDragging && _openMenuCount == 0)
                    SetExpanded(false);
            };

            _stage = new Grid
            {
                Margin = new Thickness(ShadowMargin),
                Background = Brushes.Transparent
            };

            // -----------------------------------------------------------------
            //  1) GENİŞLETİLMİŞ HAL: DYNAMIC ISLAND KAPSÜL (Seçenek 1)
            // -----------------------------------------------------------------
            _expandedScale = new ScaleTransform(1.0, 1.0);
            _expandedShell = new Border
            {
                Height = ExpandedHeight,
                CornerRadius = new CornerRadius(22),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                ClipToBounds = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _expandedScale,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Color.FromRgb(0x00, 0x00, 0x00),
                    BlurRadius = 18,
                    ShadowDepth = 4,
                    Opacity = 0.58
                }
            };

            var capsuleClip = new Border
            {
                CornerRadius = new CornerRadius(21),
                ClipToBounds = true
            };
            var capsuleGrid = new Grid();

            // Koyu füme cam katmanı
            var tint = new Border
            {
                CornerRadius = new CornerRadius(21),
                Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x0C, 0x11, 0x1B)),
                IsHitTestVisible = false
            };
            capsuleGrid.Children.Add(tint);

            // Üst elektrik mavisi ince ışıltı şeridi (Dynamic Island shimmer)
            var topShimmerBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5)
            };
            topShimmerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x38, 0xBD, 0xF8), 0.0));
            topShimmerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0x38, 0xBD, 0xF8), 0.30));
            topShimmerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, 0xBA, 0xE6, 0xFD), 0.50));
            topShimmerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0x38, 0xBD, 0xF8), 0.70));
            topShimmerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x38, 0xBD, 0xF8), 1.0));
            topShimmerBrush.Freeze();

            capsuleGrid.Children.Add(new Border
            {
                Height = 1.5,
                Margin = new Thickness(24, 0, 24, 0),
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Background = topShimmerBrush
            });

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 10, 0)
            };

            // Sürükleme tutamağı (ince 6 nokta)
            var grip = new Border
            {
                Width = 18,
                Height = 30,
                Margin = new Thickness(0, 0, 4, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeAll,
                ToolTip = "Çubuğu taşımak için sürükle · Seçenekler için sağ tıkla",
                Child = MakeVectorIcon(
                    "M 9,7 A 1,1 0 1 0 9.01,7 Z M 15,7 A 1,1 0 1 0 15.01,7 Z M 9,12 A 1,1 0 1 0 9.01,12 Z M 15,12 A 1,1 0 1 0 15.01,12 Z M 9,17 A 1,1 0 1 0 9.01,17 Z M 15,17 A 1,1 0 1 0 15.01,17 Z",
                    new SolidColorBrush(Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF)), 14, 1.8)
            };
            grip.MouseLeftButtonDown += OnDragStart;
            grip.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                ShowBarMenu(grip);
            };
            row.Children.Add(grip);

            // Dinamik Sayfa Sekmeleri (seçili sekmede elektrik mavisi alt çizgi)
            _pagesPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(_pagesPanel);

            row.Children.Add(MakeDivider());

            // Sade 4 Temel Aksiyon (Ara · Tutanak · + · ···)
            var neutralStroke = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            var accentStroke = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));

            var searchBtn = MakeActionBtn(
                MakeVectorIcon("M 10.5,4 A 6.5,6.5 0 1 0 10.51,4 Z M 15.5,15.5 L 20,20", accentStroke, 15, 2.0),
                "Ara (Ctrl+Alt+Space)");
            searchBtn.Click += (s, e) => _app.ShowQuickSearch();
            row.Children.Add(searchBtn);

            var tutanakBtn = MakeActionBtn(
                MakeVectorIcon("M 6,3.5 L 14,3.5 L 18.5,8 L 18.5,20.5 L 6,20.5 Z M 14,3.5 L 14,8 L 18.5,8 M 9,12.5 L 15,12.5 M 9,16 L 13.5,16", neutralStroke, 15, 1.8),
                "Tutanak Takip");
            tutanakBtn.Click += (s, e) => TutanakDialog.Show(_app);
            row.Children.Add(tutanakBtn);

            var addBtn = MakeActionBtn(
                MakeVectorIcon("M 12,5 L 12,19 M 5,12 L 19,12", accentStroke, 15, 2.1),
                "Yeni çit · Sağ tık: Klasör veya Ağ Paylaşımı bağla");
            addBtn.Click += (s, e) => _app.NewFence();
            addBtn.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var m = CreateHudMenu();
                var m1 = new MenuItem { Header = "Yeni Çit" };
                m1.Click += (s2, e2) => _app.NewFence();
                var m2 = new MenuItem { Header = "Klasör Bağla…" };
                m2.Click += (s2, e2) => _app.NewPortalFence();
                var m3 = new MenuItem { Header = "Ağ Paylaşımı Bağla (\\\\PC\\Paylasim)…" };
                m3.Click += (s2, e2) => _app.NewNetworkPortalFence();
                m.Items.Add(m1);
                m.Items.Add(m2);
                m.Items.Add(m3);
                OpenHudMenu(m, addBtn);
            };
            row.Children.Add(addBtn);

            var moreBtn = MakeActionBtn(
                MakeVectorIcon("M 6,12 A 1.3,1.3 0 1 0 6.01,12 Z M 12,12 A 1.3,1.3 0 1 0 12.01,12 Z M 18,12 A 1.3,1.3 0 1 0 18.01,12 Z", neutralStroke, 15, 2.0),
                "Diğer seçenekler");
            moreBtn.Click += (s, e) => ShowMoreMenu(moreBtn);
            row.Children.Add(moreBtn);

            // Sabitlenmiş Kısayollar (yalnızca içine öğe sürüklenince görünür)
            _pinDivider = MakeDivider();
            _pinDivider.Visibility = Visibility.Collapsed;
            row.Children.Add(_pinDivider);

            _pinPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                AllowDrop = true,
                Visibility = Visibility.Collapsed
            };
            _pinPanel.DragOver += OnPinDragOver;
            _pinPanel.Drop += OnPinDrop;
            row.Children.Add(_pinPanel);

            capsuleGrid.Children.Add(row);
            capsuleClip.Child = capsuleGrid;
            _expandedShell.Child = capsuleClip;

            // -----------------------------------------------------------------
            //  2) KAPALI / BOŞTA HAL: ANİMASYONLU YÜZEN CAM KÜRE (Seçenek E)
            // -----------------------------------------------------------------
            _orbHost = new Grid
            {
                Width = OrbSize,
                Height = OrbSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Cursor = Cursors.Hand,
                ToolTip = "Modern Fences · Üzerine gel: Komut Çubuğu · Tekerlek: Sayfa değiştir · Sürükle: Taşı"
            };

            // Sıfır CPU maliyetli yumuşak dış parıltı (DropShadowEffect yerine frozen RadialGradientBrush)
            var orbHaloBrush = new RadialGradientBrush();
            orbHaloBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x5A, 0x38, 0xBD, 0xF8), 0.56));
            orbHaloBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x22, 0x38, 0xBD, 0xF8), 0.78));
            orbHaloBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x38, 0xBD, 0xF8), 1.0));
            orbHaloBrush.Freeze();
            _orbHost.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = OrbSize + 22,
                Height = OrbSize + 22,
                Margin = new Thickness(-11),
                Fill = orbHaloBrush,
                IsHitTestVisible = false
            });

            var orbTintBrush = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.32, 0.25),
                Center = new Point(0.45, 0.45),
                RadiusX = 0.65,
                RadiusY = 0.65
            };
            orbTintBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, 0x1A, 0x29, 0x42), 0.0));
            orbTintBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xDC, 0x0C, 0x13, 0x20), 0.62));
            orbTintBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xEC, 0x07, 0x0B, 0x14), 1.0));
            orbTintBrush.Freeze();

            var orbRimBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0.15, 0.0),
                EndPoint = new Point(0.85, 1.0)
            };
            orbRimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xD8, 0x7D, 0xD3, 0xFC), 0.0));
            orbRimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0x38, 0xBD, 0xF8), 0.5));
            orbRimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x44, 0x38, 0xBD, 0xF8), 1.0));
            orbRimBrush.Freeze();

            _orbBody = new Border
            {
                Width = OrbSize,
                Height = OrbSize,
                CornerRadius = new CornerRadius(OrbSize / 2.0),
                BorderBrush = orbRimBrush,
                BorderThickness = new Thickness(1.35)
            };

            var orbInner = new Grid();
            orbInner.Children.Add(new Border
            {
                CornerRadius = new CornerRadius((OrbSize / 2.0) - 1),
                Background = orbTintBrush,
                IsHitTestVisible = false
            });

            // Üst cam parlama hilali (3D cam küre derinliği)
            var specBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1)
            };
            specBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF), 0.0));
            specBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
            specBrush.Freeze();

            orbInner.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 22,
                Height = 11,
                Margin = new Thickness(0, 3, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center,
                Fill = specBrush,
                IsHitTestVisible = false
            });

            // Sayfa geçişi dalga halkası (ripple)
            _orbRippleScale = new ScaleTransform(0.6, 0.6);
            _orbRipple = new System.Windows.Shapes.Ellipse
            {
                Width = 28,
                Height = 28,
                Stroke = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)),
                StrokeThickness = 1.6,
                Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _orbRippleScale,
                IsHitTestVisible = false
            };
            orbInner.Children.Add(_orbRipple);

            // Sürekli nefes alan animasyonlu elektrik mavisi halka
            _orbPulseScale = new ScaleTransform(0.92, 0.92);
            _orbPulseRing = new System.Windows.Shapes.Ellipse
            {
                Width = 22,
                Height = 22,
                Stroke = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
                StrokeThickness = 1.5,
                Opacity = 0.72,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _orbPulseScale,
                IsHitTestVisible = false
            };
            orbInner.Children.Add(_orbPulseRing);

            // Işıltılı merkez çekirdek (DropShadowEffect olmadan saf gradyan parıltı)
            var coreBrush = new RadialGradientBrush();
            coreBrush.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xFF, 0xFF), 0.0));
            coreBrush.GradientStops.Add(new GradientStop(Color.FromRgb(0x7D, 0xD3, 0xFC), 0.34));
            coreBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0x38, 0xBD, 0xF8), 0.62));
            coreBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x38, 0xBD, 0xF8), 1.0));
            coreBrush.Freeze();

            _orbCoreScale = new ScaleTransform(1.0, 1.0);
            _orbCore = new System.Windows.Shapes.Ellipse
            {
                Width = 16,
                Height = 16,
                Fill = coreBrush,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _orbCoreScale,
                IsHitTestVisible = false
            };
            orbInner.Children.Add(_orbCore);

            _orbBody.Child = orbInner;
            _orbHost.Children.Add(_orbBody);
            _orbHost.MouseLeftButtonDown += OnDragStart;
            _orbHost.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                ShowBarMenu(_orbHost);
            };

            _stage.Children.Add(_expandedShell);
            _stage.Children.Add(_orbHost);
            Content = _stage;

            // Çubuğun geneline bırakılan uygulama/klasörleri sabitleme yuvasına al
            DragOver += OnPinDragOver;
            Drop += OnPinDrop;

            // Boş alana sağ tık: çubuk ayarları menüsü
            MouseRightButtonUp += (s, e) =>
            {
                if (!e.Handled)
                {
                    e.Handled = true;
                    ShowBarMenu(_isExpanded ? (UIElement)_expandedShell : _orbHost);
                }
            };

            // Üzerine gelince açılma (Yüzen Cam Küre -> Dynamic Island Kapsül)
            MouseEnter += (s, e) =>
            {
                _peekOutTimer.Stop();
                if (_app.Config.HudAutoPeek && !_isExpanded) SetExpanded(true);
            };
            MouseLeave += (s, e) =>
            {
                if (_app.Config.HudAutoPeek && !_isDragging && _openMenuCount == 0)
                {
                    _peekOutTimer.Stop();
                    _peekOutTimer.Start();
                }
            };
            DragEnter += (s, e) =>
            {
                _peekOutTimer.Stop();
                if (!_isExpanded) SetExpanded(true);
            };

            // Fare tekerleği ile sayfalar arasında hızlı geçiş
            MouseWheel += (s, e) =>
            {
                _app.Config.EnsurePages();
                if (_app.Config.PageCount <= 1) return;
                int step = e.Delta < 0 ? 1 : (_app.Config.PageCount - 1);
                _app.ShowPage((_app.Config.CurrentPage + step) % _app.Config.PageCount);
            };

            LocationChanged += (s, e) => ApplyWallpaper();
            SizeChanged += (s, e) => PositionHud();
            App.WallpaperRefreshed += ApplyWallpaper;
            Closed += (s, e) =>
            {
                StopOrbBreathing();
                App.WallpaperRefreshed -= ApplyWallpaper;
            };
        }

        private void OnDragStart(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            _isDragging = true;
            try { DragMove(); } catch { }
            finally
            {
                _isDragging = false;
                SnapAndSavePosition();
                ApplyWallpaper();
                NudgeZOrder();
            }
        }

        /// <summary>
        /// Küre artık "nefes almıyor": sabit durur.
        ///
        /// NEDEN: Bu pencere katmanlı (AllowsTransparency = true) ve üstüne bir
        /// DropShadowEffect biniyor. Sonsuz bir animasyon (RepeatBehavior.Forever)
        /// böyle bir pencerede WPF'in render döngüsünü hiç uyutmaz; uygulama boşta
        /// dururken de her karede yeniden çizilir ve sürekli CPU harcar.
        /// Projenin kendi kuralı da bunu yasaklıyor: masaüstünde sürekli açık
        /// kalan pencerelerde döngüsel/sonsuz animasyon kullanılmaz.
        /// Sayfa değişiminde tek seferlik PulsePageIndicator() canlılığı veriyor.
        /// </summary>
        private void StartOrbBreathing()
        {
            if (_orbAnimRunning) return;
            _orbAnimRunning = true;
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseRing.BeginAnimation(OpacityProperty, null);
            _orbPulseScale.ScaleX = 1.0;
            _orbPulseScale.ScaleY = 1.0;
            _orbPulseRing.Opacity = 0.72;
        }

        private void StopOrbBreathing()
        {
            if (!_orbAnimRunning) return;
            _orbAnimRunning = false;
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseRing.BeginAnimation(OpacityProperty, null);
            _orbCoreScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _orbCoreScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _orbPulseScale.ScaleX = 1.0;
            _orbPulseScale.ScaleY = 1.0;
            _orbPulseRing.Opacity = 0.72;
            _orbCoreScale.ScaleX = 1.0;
            _orbCoreScale.ScaleY = 1.0;
        }

        private static Border MakeDivider()
        {
            return new Border
            {
                Width = 1,
                Height = 18,
                Margin = new Thickness(6, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF))
            };
        }

        private static System.Windows.Shapes.Path MakeRawPath(string data, Brush stroke, double thickness)
        {
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Stroke = stroke,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
        }

        private static UIElement WrapCanvas(System.Windows.Shapes.Path p, double size)
        {
            var c = new Canvas { Width = 24, Height = 24 };
            c.Children.Add(p);
            return new Viewbox { Width = size, Height = size, Child = c };
        }

        private static UIElement MakeVectorIcon(string data, Brush stroke, double size, double thickness)
        {
            return WrapCanvas(MakeRawPath(data, stroke, thickness), size);
        }

        private static Button MakeActionBtn(UIElement content, string tooltip)
        {
            return new Button
            {
                Width = 30,
                Height = 30,
                Margin = new Thickness(2, 0, 2, 0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                ToolTip = tooltip,
                Content = content,
                Template = MakeCircleButtonTemplate()
            };
        }

        private void SetExpanded(bool expand)
        {
            if (_isExpanded == expand)
            {
                if (!expand) StartOrbBreathing();
                return;
            }

            if (_isExpanded && _expandedShell.ActualWidth > 80)
                _lastExpandedWidth = _expandedShell.ActualWidth;

            _isExpanded = expand;
            if (expand)
            {
                StopOrbBreathing();
                _orbHost.Visibility = Visibility.Collapsed;
                _expandedShell.Visibility = Visibility.Visible;

                if (IsLoaded)
                {
                    var sx = new DoubleAnimation(0.82, 1.0, new Duration(TimeSpan.FromMilliseconds(180)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    var op = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(160)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    sx.Completed += (s, e) => { _expandedScale.BeginAnimation(ScaleTransform.ScaleXProperty, null); _expandedScale.ScaleX = 1.0; };
                    op.Completed += (s, e) => { _expandedShell.BeginAnimation(OpacityProperty, null); _expandedShell.Opacity = 1.0; };
                    _expandedScale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
                    _expandedShell.BeginAnimation(OpacityProperty, op);
                }
            }
            else
            {
                _expandedShell.Visibility = Visibility.Collapsed;
                _orbHost.Visibility = Visibility.Visible;
                StartOrbBreathing();

                if (IsLoaded)
                {
                    var op = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(180)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    op.Completed += (s, e) => { _orbHost.BeginAnimation(OpacityProperty, null); _orbHost.Opacity = 1.0; };
                    _orbHost.BeginAnimation(OpacityProperty, op);
                }
            }

            UpdateLayout();
            PositionHud();
        }

        public void PulsePageIndicator()
        {
            if (!_isExpanded && IsVisible)
            {
                try
                {
                    var rScale = new DoubleAnimation(0.55, 1.32, new Duration(TimeSpan.FromMilliseconds(460)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    var rOp = new DoubleAnimation(0.95, 0.0, new Duration(TimeSpan.FromMilliseconds(460)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    rOp.Completed += (s, e) =>
                    {
                        _orbRipple.BeginAnimation(OpacityProperty, null);
                        _orbRipple.Opacity = 0;
                    };
                    _orbRippleScale.BeginAnimation(ScaleTransform.ScaleXProperty, rScale);
                    _orbRippleScale.BeginAnimation(ScaleTransform.ScaleYProperty, rScale);
                    _orbRipple.BeginAnimation(OpacityProperty, rOp);
                }
                catch { }
            }
        }

        private ContextMenu CreateHudMenu()
        {
            var m = new ContextMenu();
            var st = Application.Current != null
                ? Application.Current.TryFindResource("FenceContextMenuStyle") as Style
                : null;
            if (st != null) m.Style = st;
            m.Opened += (s, e) => { _openMenuCount++; _peekOutTimer.Stop(); };
            m.Closed += (s, e) =>
            {
                _openMenuCount = Math.Max(0, _openMenuCount - 1);
                if (ReferenceEquals(_activeMenu, m)) _activeMenu = null;
                if (_app.Config.HudAutoPeek && !IsMouseOver && !_isDragging && _openMenuCount == 0)
                {
                    _peekOutTimer.Stop();
                    _peekOutTimer.Start();
                }
            };
            return m;
        }

        private static Separator CreateHudSeparator()
        {
            var sep = new Separator();
            var st = Application.Current != null
                ? Application.Current.TryFindResource("FenceMenuSeparatorStyle") as Style
                : null;
            if (st != null) sep.Style = st;
            return sep;
        }

        private static MenuItem CreateHudSubMenu(string header)
        {
            var mi = new MenuItem { Header = header };
            var st = Application.Current != null
                ? Application.Current.TryFindResource("FenceMenuItemStyle") as Style
                : null;
            if (st != null) mi.ItemContainerStyle = st;
            return mi;
        }

        private void OpenHudMenu(ContextMenu menu, UIElement target)
        {
            if (menu == null) return;
            try
            {
                if (_activeMenu != null && !ReferenceEquals(_activeMenu, menu))
                {
                    try { _activeMenu.IsOpen = false; } catch { }
                }
                _activeMenu = menu;
                menu.PlacementTarget = target ?? (UIElement)_stage;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                menu.IsOpen = true;
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
        }

        private void ShowBarMenu(UIElement target)
        {
            try
            {
                var menu = CreateHudMenu();
                var mBottom = new MenuItem { Header = "Alt Ortaya Sıfırla" };
                mBottom.Click += (s, e) =>
                {
                    _app.Config.HudX = double.NaN;
                    _app.Config.HudY = double.NaN;
                    _app.SaveConfig();
                    PositionHud();
                };
                menu.Items.Add(mBottom);

                var mTop = new MenuItem { Header = "Üst Ortaya Al" };
                mTop.Click += (s, e) =>
                {
                    var wa = SystemParameters.WorkArea;
                    double w = _lastExpandedWidth > 80 ? _lastExpandedWidth : 340;
                    _app.Config.HudX = Math.Round(wa.Left + (wa.Width - w) / 2.0);
                    _app.Config.HudY = Math.Round(wa.Top + 14.0);
                    _app.SaveConfig();
                    PositionHud();
                };
                menu.Items.Add(mTop);

                var mPeek = new MenuItem
                {
                    Header = "Üzerine Gelince Aç (Yüzen Cam Küre)",
                    IsCheckable = true,
                    IsChecked = _app.Config.HudAutoPeek
                };
                mPeek.Click += (s, e) =>
                {
                    _app.Config.HudAutoPeek = mPeek.IsChecked;
                    _app.SaveConfig();
                    if (!_app.Config.HudAutoPeek) SetExpanded(true);
                    else if (!IsMouseOver && _openMenuCount == 0) SetExpanded(false);
                };
                menu.Items.Add(mPeek);

                var mWheel = new MenuItem
                {
                    Header = "Masaüstünde Tekerlekle Sayfa Değiştir",
                    IsCheckable = true,
                    IsChecked = _app.Config.DesktopWheelPages
                };
                mWheel.Click += (s, e) => _app.SetDesktopWheelPages(mWheel.IsChecked);
                menu.Items.Add(mWheel);

                var mType = new MenuItem
                {
                    Header = "Masaüstünde Yaz-Bul (ör. eska)",
                    IsCheckable = true,
                    IsChecked = _app.Config.DesktopTypeSearch
                };
                mType.Click += (s, e) => _app.SetDesktopTypeSearch(mType.IsChecked);
                menu.Items.Add(mType);

                menu.Items.Add(CreateHudSeparator());
                var mHide = new MenuItem { Header = "Alt Çubuğu Gizle" };
                mHide.Click += (s, e) => _app.SetPageHudVisible(false);
                menu.Items.Add(mHide);

                OpenHudMenu(menu, target);
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
        }

        private void ShowPageMenu(int pageIndex, UIElement target)
        {
            try
            {
                _app.Config.EnsurePages();
                if (pageIndex < 0 || pageIndex >= _app.Config.PageCount) return;

                var menu = CreateHudMenu();
                string curName = _app.Config.GetPageLabel(pageIndex);

                var mRename = new MenuItem { Header = "Sayfayı Adlandır…" };
                mRename.Click += (s, e) =>
                {
                    _app.Config.EnsurePages();
                    if (pageIndex < 0 || pageIndex >= _app.Config.PageNames.Count) return;
                    string input = PromptDialog.Show("Sayfa adı:", "Sayfayı Adlandır", curName);
                    if (!string.IsNullOrWhiteSpace(input))
                    {
                        _app.Config.PageNames[pageIndex] = input.Trim();
                        _app.SaveConfig();
                        RefreshState(_allHiddenState);
                    }
                };
                menu.Items.Add(mRename);

                var mIcon = CreateHudSubMenu("Sayfa Simgesi");
                string curIcon = (pageIndex < _app.Config.PageIcons.Count && _app.Config.PageIcons[pageIndex] != null)
                    ? _app.Config.PageIcons[pageIndex] : "none";
                var stroke = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
                for (int ii = 0; ii < FenceIcons.All.Length; ii++)
                {
                    var def = FenceIcons.All[ii];
                    var mi = new MenuItem
                    {
                        Header = def.Label,
                        IsCheckable = true,
                        IsChecked = string.Equals(curIcon, def.Key, StringComparison.OrdinalIgnoreCase),
                        Icon = FenceIcons.CreateIconElement(def.Key, stroke, 13)
                    };
                    mi.Click += (s, ev) =>
                    {
                        _app.Config.EnsurePages();
                        if (pageIndex < 0 || pageIndex >= _app.Config.PageIcons.Count) return;
                        _app.Config.PageIcons[pageIndex] = def.Key;
                        _app.SaveConfig();
                        RefreshState(_allHiddenState);
                    };
                    mIcon.Items.Add(mi);
                }
                menu.Items.Add(mIcon);

                menu.Items.Add(CreateHudSeparator());

                if (_app.Config.PageCount < 12)
                {
                    var mAdd = new MenuItem { Header = "Yeni Sayfa Ekle…" };
                    mAdd.Click += (s, e) =>
                    {
                        string nm = PromptDialog.Show("Yeni sayfa adı:", "Yeni Sayfa", "Sayfa " + (_app.Config.PageCount + 1));
                        if (!string.IsNullOrWhiteSpace(nm)) _app.AddPage(nm.Trim());
                    };
                    menu.Items.Add(mAdd);
                }

                var mDel = new MenuItem
                {
                    Header = "Sayfayı Sil",
                    IsEnabled = _app.Config.PageCount > 1
                };
                mDel.Click += (s, e) =>
                {
                    int fenceCount = _app.CountFencesOnPage(pageIndex);
                    if (fenceCount > 0)
                    {
                        var ans = MessageBox.Show(
                            "\"" + curName + "\" sayfasındaki " + fenceCount + " çit silinmeyecek, bir önceki sayfaya taşınacak.\n\nSayfa silinsin mi?",
                            "Sayfayı Sil",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);
                        if (ans != MessageBoxResult.Yes) return;
                    }
                    _app.DeletePage(pageIndex);
                };
                menu.Items.Add(mDel);

                OpenHudMenu(menu, target);
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
        }

        private void ShowMoreMenu(UIElement target)
        {
            try
            {
                var menu = CreateHudMenu();

                bool anyExp = _app.AreAnyExpandedOnPage();
                var mCol = new MenuItem { Header = anyExp ? "Bu Sayfadaki Çitleri Daralt" : "Bu Sayfadaki Çitleri Genişlet" };
                mCol.Click += (s, e) => _app.ToggleCollapseAllOnPage();
                menu.Items.Add(mCol);

                bool allLocked = _app.AreAllLockedOnPage();
                var mLock = new MenuItem { Header = allLocked ? "Bu Sayfadaki Kilitleri Aç" : "Bu Sayfadaki Çitleri Kilitle" };
                mLock.Click += (s, e) => _app.ToggleLockAllOnPage();
                menu.Items.Add(mLock);

                var mHideAll = new MenuItem { Header = _allHiddenState ? "Tüm Çitleri Göster" : "Tüm Çitleri Gizle" };
                mHideAll.Click += (s, e) => _app.ToggleHideAll();
                menu.Items.Add(mHideAll);

                var mSnapSub = CreateHudSubMenu("Düzen Yedekleri");
                var snaps = _app.GetSnapshots();
                if (snaps.Count == 0)
                {
                    mSnapSub.Items.Add(new MenuItem { Header = "(Kayıtlı yedek yok)", IsEnabled = false });
                }
                else
                {
                    foreach (var snap in snaps)
                    {
                        string sName = snap;
                        var mi = new MenuItem { Header = sName };
                        mi.Click += (s, e) => _app.RestoreSnapshot(sName);
                        mSnapSub.Items.Add(mi);
                    }
                }
                mSnapSub.Items.Add(CreateHudSeparator());
                var mSave = new MenuItem { Header = "Yeni Düzen Yedeği Kaydet…" };
                mSave.Click += (s, e) =>
                {
                    string nm = PromptDialog.Show("Yedek adı:", "Düzeni Kaydet",
                        "Düzen " + DateTime.Now.ToString("dd.MM HH-mm"));
                    if (!string.IsNullOrWhiteSpace(nm)) _app.SaveSnapshot(nm.Trim());
                };
                mSnapSub.Items.Add(mSave);
                var mManage = new MenuItem { Header = "Yedekleri Yönet…" };
                mManage.Click += (s, e) => SnapshotDialog.Show(_app);
                mSnapSub.Items.Add(mManage);
                menu.Items.Add(mSnapSub);

                menu.Items.Add(CreateHudSeparator());

                if (_app.Config.PageCount < 12)
                {
                    var mAddPg = new MenuItem { Header = "Yeni Sayfa Ekle…" };
                    mAddPg.Click += (s, e) =>
                    {
                        string nm = PromptDialog.Show("Yeni sayfa adı:", "Yeni Sayfa", "Sayfa " + (_app.Config.PageCount + 1));
                        if (!string.IsNullOrWhiteSpace(nm)) _app.AddPage(nm.Trim());
                    };
                    menu.Items.Add(mAddPg);
                }

                var mPeek = new MenuItem
                {
                    Header = "Üzerine Gelince Aç (Yüzen Cam Küre)",
                    IsCheckable = true,
                    IsChecked = _app.Config.HudAutoPeek
                };
                mPeek.Click += (s, e) =>
                {
                    _app.Config.HudAutoPeek = mPeek.IsChecked;
                    _app.SaveConfig();
                    if (!_app.Config.HudAutoPeek) SetExpanded(true);
                    else if (!IsMouseOver && _openMenuCount == 0) SetExpanded(false);
                };
                menu.Items.Add(mPeek);

                var mWheel = new MenuItem
                {
                    Header = "Masaüstünde Tekerlekle Sayfa Değiştir",
                    IsCheckable = true,
                    IsChecked = _app.Config.DesktopWheelPages
                };
                mWheel.Click += (s, e) => _app.SetDesktopWheelPages(mWheel.IsChecked);
                menu.Items.Add(mWheel);

                var mType = new MenuItem
                {
                    Header = "Masaüstünde Yaz-Bul (ör. eska)",
                    IsCheckable = true,
                    IsChecked = _app.Config.DesktopTypeSearch
                };
                mType.Click += (s, e) => _app.SetDesktopTypeSearch(mType.IsChecked);
                menu.Items.Add(mType);

                menu.Items.Add(CreateHudSeparator());
                var mHideHud = new MenuItem { Header = "Alt Çubuğu Gizle" };
                mHideHud.Click += (s, e) => _app.SetPageHudVisible(false);
                menu.Items.Add(mHideHud);

                OpenHudMenu(menu, target);
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
        }

        private void ShowAllPagesDropdown(UIElement target)
        {
            try
            {
                _app.Config.EnsurePages();
                var menu = CreateHudMenu();
                for (int i = 0; i < _app.Config.PageCount; i++)
                {
                    int pg = i;
                    int cnt = _app.CountFencesOnPage(pg);
                    string lbl = _app.Config.GetPageLabel(pg) + (cnt > 0 ? " (" + cnt + ")" : "");
                    var mi = new MenuItem
                    {
                        Header = lbl,
                        IsCheckable = true,
                        IsChecked = pg == _app.Config.CurrentPage
                    };
                    mi.Click += (s, e) => _app.ShowPage(pg);
                    menu.Items.Add(mi);
                }
                menu.Items.Add(CreateHudSeparator());
                if (_app.Config.PageCount < 12)
                {
                    var mAdd = new MenuItem { Header = "+ Yeni Sayfa Ekle…" };
                    mAdd.Click += (s, e) =>
                    {
                        string nm = PromptDialog.Show("Yeni sayfa adı:", "Yeni Sayfa", "Sayfa " + (_app.Config.PageCount + 1));
                        if (!string.IsNullOrWhiteSpace(nm)) _app.AddPage(nm.Trim());
                    };
                    menu.Items.Add(mAdd);
                }
                var mRen = new MenuItem { Header = "Bu Sayfayı Adlandır…" };
                mRen.Click += (s, e) =>
                {
                    _app.Config.EnsurePages();
                    int cur = _app.Config.CurrentPage;
                    if (cur < 0 || cur >= _app.Config.PageNames.Count) return;
                    string nm = PromptDialog.Show("Sayfa adı:", "Sayfayı Adlandır", _app.Config.GetPageLabel(cur));
                    if (!string.IsNullOrWhiteSpace(nm))
                    {
                        _app.Config.PageNames[cur] = nm.Trim();
                        _app.SaveConfig();
                        RefreshState(_allHiddenState);
                    }
                };
                menu.Items.Add(mRen);

                var mDel = new MenuItem { Header = "Bu Sayfayı Sil", IsEnabled = _app.Config.PageCount > 1 };
                mDel.Click += (s, e) =>
                {
                    int cur = _app.Config.CurrentPage;
                    int fc = _app.CountFencesOnPage(cur);
                    if (fc > 0)
                    {
                        var ans = MessageBox.Show(
                            "\"" + _app.Config.GetPageLabel(cur) + "\" sayfasındaki " + fc + " çit bir önceki sayfaya taşınacak.\n\nSayfa silinsin mi?",
                            "Sayfayı Sil", MessageBoxButton.YesNo, MessageBoxImage.Question);
                        if (ans != MessageBoxResult.Yes) return;
                    }
                    _app.DeletePage(cur);
                };
                menu.Items.Add(mDel);

                OpenHudMenu(menu, target);
            }
            catch (Exception ex)
            {
                App.LogError(ex);
            }
        }

        private void OnPinDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Link;
                e.Handled = true;
            }
        }

        private void OnPinDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            bool changed = false;
            foreach (var p in paths)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                if (_app.Config.DockPins.Count >= 6) break;
                if (!_app.Config.DockPins.Contains(p))
                {
                    _app.Config.DockPins.Add(p);
                    changed = true;
                }
            }
            if (changed)
            {
                _app.SaveConfig();
                RebuildPins();
                PositionHud();
            }
            e.Handled = true;
        }

        private void RebuildPins()
        {
            _pinPanel.Children.Clear();
            var pins = _app.Config.DockPins;
            if (pins == null || pins.Count == 0)
            {
                _pinDivider.Visibility = Visibility.Collapsed;
                _pinPanel.Visibility = Visibility.Collapsed;
                return;
            }
            _pinDivider.Visibility = Visibility.Visible;
            _pinPanel.Visibility = Visibility.Visible;

            foreach (var path in pins.ToArray())
            {
                string pinPath = path;
                string label = Path.GetFileNameWithoutExtension(pinPath);
                if (string.IsNullOrWhiteSpace(label))
                    label = Path.GetFileName(pinPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(label)) label = pinPath;

                var imgSrc = Native.GetIconSource(pinPath, 24);
                UIElement content = imgSrc != null
                    ? (UIElement)new System.Windows.Controls.Image
                    {
                        Source = imgSrc,
                        Width = 19,
                        Height = 19,
                        SnapsToDevicePixels = true
                    }
                    : MakeVectorIcon("M 4,4 L 20,4 L 20,20 L 4,20 Z",
                        new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)), 15, 1.8);

                var btn = new Button
                {
                    Width = 30,
                    Height = 30,
                    Margin = new Thickness(1.5, 0, 1.5, 0),
                    Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    ToolTip = label + "\n(Sağ tık: Sabitlemeyi kaldır)",
                    Content = content,
                    Template = MakeCircleButtonTemplate()
                };
                btn.Click += (s, e) =>
                {
                    try { Process.Start(new ProcessStartInfo { FileName = pinPath, UseShellExecute = true }); }
                    catch { }
                };
                btn.MouseRightButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    var m = CreateHudMenu();
                    var mOpen = new MenuItem { Header = "Aç" };
                    mOpen.Click += (s2, e2) =>
                    {
                        try { Process.Start(new ProcessStartInfo { FileName = pinPath, UseShellExecute = true }); }
                        catch { }
                    };
                    var mRem = new MenuItem { Header = "Sabitlemeyi Kaldır" };
                    mRem.Click += (s2, e2) =>
                    {
                        _app.Config.DockPins.Remove(pinPath);
                        _app.SaveConfig();
                        RebuildPins();
                        PositionHud();
                    };
                    m.Items.Add(mOpen);
                    m.Items.Add(mRem);
                    OpenHudMenu(m, btn);
                };
                _pinPanel.Children.Add(btn);
            }
        }

        private void SnapAndSavePosition()
        {
            var wa = SystemParameters.WorkArea;
            double visW = _isExpanded
                ? (_expandedShell.ActualWidth > 80 ? _expandedShell.ActualWidth : _lastExpandedWidth)
                : OrbSize;
            double visH = _isExpanded ? ExpandedHeight : OrbSize;

            double visLeft = Left + ShadowMargin;
            double visTop = Top + ShadowMargin;

            double cx = wa.Left + (wa.Width - visW) / 2.0;
            if (Math.Abs(visLeft - cx) < 28) visLeft = Math.Round(cx);
            if (visLeft < wa.Left + 8) visLeft = wa.Left + 8;
            if (visLeft + visW > wa.Right - 8) visLeft = Math.Max(wa.Left + 8, wa.Right - visW - 8);
            if (visTop < wa.Top + 8) visTop = wa.Top + 8;
            if (visTop + visH > wa.Bottom - 8) visTop = Math.Max(wa.Top + 8, wa.Bottom - visH - 8);

            Left = Math.Round(visLeft - ShadowMargin);
            Top = Math.Round(visTop - ShadowMargin);

            // Genişlemiş çubuğun mantıksal sol-üst koordinatını kaydet
            double expW = _lastExpandedWidth > 80 ? _lastExpandedWidth : 340;
            if (_isExpanded)
            {
                _app.Config.HudX = Math.Round(visLeft);
                _app.Config.HudY = Math.Round(visTop);
            }
            else
            {
                double orbCenterX = visLeft + OrbSize / 2.0;
                _app.Config.HudX = Math.Round(orbCenterX - expW / 2.0);
                bool isTopHalf = visTop < (wa.Top + wa.Height / 2.0);
                _app.Config.HudY = Math.Round(isTopHalf ? visTop : (visTop + OrbSize - ExpandedHeight));
            }
            _app.SaveConfig();
        }

        private static ControlTemplate MakeCircleButtonTemplate()
        {
            var ct = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(15));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            var g = new FrameworkElementFactory(typeof(Grid));
            var hover = new FrameworkElementFactory(typeof(Border));
            hover.Name = "HoverOverlay";
            hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(15));
            hover.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            hover.SetValue(UIElement.IsHitTestVisibleProperty, false);
            g.AppendChild(hover);
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            cp.SetBinding(MarginProperty, new System.Windows.Data.Binding("Padding")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            g.AppendChild(cp);
            bd.AppendChild(g);
            ct.VisualTree = bd;
            var hoverTrig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrig.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)), "HoverOverlay"));
            ct.Triggers.Add(hoverTrig);
            return ct;
        }

        private static ControlTemplate MakeTabButtonTemplate()
        {
            var ct = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            var g = new FrameworkElementFactory(typeof(Grid));
            var hover = new FrameworkElementFactory(typeof(Border));
            hover.Name = "HoverOverlay";
            hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            hover.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            hover.SetValue(UIElement.IsHitTestVisibleProperty, false);
            g.AppendChild(hover);
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            cp.SetBinding(MarginProperty, new System.Windows.Data.Binding("Padding")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            g.AppendChild(cp);
            bd.AppendChild(g);
            ct.VisualTree = bd;
            var hoverTrig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrig.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)), "HoverOverlay"));
            ct.Triggers.Add(hoverTrig);
            return ct;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeDesktopWidget(hwnd);
                var src = HwndSource.FromHwnd(hwnd);
                if (src != null)
                    src.AddHook(WndProc);
                PositionHud();
                ApplyWallpaper();
            }
            catch { }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_WINDOWPOSCHANGING)
            {
                var wp = (WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(WINDOWPOS));
                if (_isDragging)
                {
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
            return IntPtr.Zero;
        }

        public void NudgeZOrder()
        {
            if (!IsVisible || _isDragging) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) Native.PlaceAboveDesktop(hwnd);
            }
            catch { }
        }

        /// <summary>Bekçinin tek taramasının sonucunu kullanan sürüm.</summary>
        public void NudgeZOrder(IntPtr target, List<IntPtr> inSlot)
        {
            if (!IsVisible || _isDragging) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                if (inSlot != null && inSlot.Contains(hwnd)) return;
                Native.PlaceAt(hwnd, target);
            }
            catch { }
        }

        private void PositionHud()
        {
            if (_isDragging) return;
            var wa = SystemParameters.WorkArea;
            if (_isExpanded && _expandedShell.ActualWidth > 80)
                _lastExpandedWidth = _expandedShell.ActualWidth;

            double visW = _isExpanded
                ? (_expandedShell.ActualWidth > 80 ? _expandedShell.ActualWidth : _lastExpandedWidth)
                : OrbSize;
            double visH = _isExpanded ? ExpandedHeight : OrbSize;

            double visX, visY;
            if (!double.IsNaN(_app.Config.HudX) && !double.IsNaN(_app.Config.HudY))
            {
                double centerX = _app.Config.HudX + _lastExpandedWidth / 2.0;
                visX = _isExpanded ? _app.Config.HudX : (centerX - visW / 2.0);
                visX = Math.Max(wa.Left + 8, Math.Min(visX, wa.Right - visW - 8));
                bool isTopHalf = _app.Config.HudY < (wa.Top + wa.Height / 2.0);
                visY = isTopHalf
                    ? _app.Config.HudY
                    : (_app.Config.HudY + ExpandedHeight - visH);
                visY = Math.Max(wa.Top + 8, Math.Min(visY, wa.Bottom - visH - 8));
            }
            else
            {
                double screenBottom = SystemParameters.PrimaryScreenHeight;
                double taskbarGap = (screenBottom - wa.Bottom) < 20 ? 58.0 : 14.0;
                visX = Math.Round(wa.Left + (wa.Width - visW) / 2.0);
                visY = Math.Round(wa.Bottom - visH - taskbarGap);
            }

            Left = Math.Round(visX - ShadowMargin);
            Top = Math.Round(visY - ShadowMargin);
            ApplyWallpaper();
        }

        private void ApplyWallpaper()
        {
            var target = _isExpanded ? _expandedShell : _orbBody;
            var img = App.BlurredWallpaper;
            if (img == null)
            {
                if (!ReferenceEquals(target.Background, _fallbackBg))
                    target.Background = _fallbackBg;
                return;
            }
            double k = App.WallScale > 0 ? App.WallScale : 1.0;
            double visX = (double.IsNaN(Left) ? 0 : Left) + ShadowMargin;
            double visY = (double.IsNaN(Top) ? 0 : Top) + ShadowMargin;
            double visW = _isExpanded
                ? (_expandedShell.ActualWidth > 1 ? _expandedShell.ActualWidth : _lastExpandedWidth)
                : OrbSize;
            double visH = _isExpanded ? ExpandedHeight : OrbSize;

            var vb = new Rect((visX - App.WallLeft) * k, (visY - App.WallTop) * k,
                              Math.Max(1, visW * k), Math.Max(1, visH * k));
            var brush = target.Background as ImageBrush;
            if (brush == null || !ReferenceEquals(brush.ImageSource, img))
            {
                target.Background = new ImageBrush(img)
                {
                    Stretch = Stretch.Fill,
                    ViewboxUnits = BrushMappingMode.Absolute,
                    ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                    Viewport = new Rect(0, 0, 1, 1),
                    Viewbox = vb
                };
            }
            else brush.Viewbox = vb;
        }

        public void RefreshState(bool allHidden)
        {
            _allHiddenState = allHidden;
            if (!_app.Config.ShowPageHud)
            {
                StopOrbBreathing();
                if (IsVisible) Hide();
                return;
            }

            _app.Config.EnsurePages();
            _pagesPanel.Children.Clear();

            var accentCyan = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            var activeGlow = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Color.FromRgb(0x38, 0xBD, 0xF8),
                BlurRadius = 8,
                ShadowDepth = 0,
                Opacity = 0.9
            };

            if (_app.Config.PageCount <= 5)
            {
                for (int i = 0; i < _app.Config.PageCount; i++)
                {
                    int pg = i;
                    bool active = pg == _app.Config.CurrentPage;
                    int count = _app.CountFencesOnPage(pg);
                    bool hasFences = count > 0;
                    string label = _app.Config.GetPageLabel(pg);
                    string iconKey = (pg < _app.Config.PageIcons.Count && _app.Config.PageIcons[pg] != null)
                        ? _app.Config.PageIcons[pg] : "none";

                    var fg = active
                        ? Brushes.White
                        : new SolidColorBrush(hasFences
                            ? Color.FromArgb(0xDC, 0xE2, 0xE8, 0xF0)
                            : Color.FromArgb(0x88, 0xCB, 0xD5, 0xE1));

                    var tabGrid = new Grid { Height = 32 };
                    var line = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 0, 2)
                    };
                    if (!string.IsNullOrWhiteSpace(iconKey) && !string.Equals(iconKey, "none", StringComparison.OrdinalIgnoreCase))
                    {
                        var ic = FenceIcons.CreateIconElement(iconKey, active ? new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)) : fg, 13);
                        line.Children.Add(new Border
                        {
                            Margin = new Thickness(0, 0, 5, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = ic
                        });
                    }
                    line.Children.Add(new TextBlock
                    {
                        Text = label,
                        Foreground = fg,
                        FontSize = 12.5,
                        FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    tabGrid.Children.Add(line);

                    // Seçili sekmede parlak elektrik mavisi alt çizgi (Dynamic Island stili)
                    if (active)
                    {
                        tabGrid.Children.Add(new Border
                        {
                            Width = 22,
                            Height = 2.5,
                            CornerRadius = new CornerRadius(1.25),
                            VerticalAlignment = VerticalAlignment.Bottom,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 0, 0, 1),
                            Background = accentCyan,
                            Effect = activeGlow,
                            IsHitTestVisible = false
                        });
                    }
                    else if (hasFences)
                    {
                        tabGrid.Children.Add(new System.Windows.Shapes.Ellipse
                        {
                            Width = 3.5,
                            Height = 3.5,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 0, 0, 1.5),
                            Fill = new SolidColorBrush(Color.FromArgb(0x66, 0x38, 0xBD, 0xF8)),
                            IsHitTestVisible = false
                        });
                    }

                    var b = new Button
                    {
                        MinWidth = 32,
                        Height = 32,
                        Margin = new Thickness(2, 0, 2, 0),
                        Padding = new Thickness(10, 0, 10, 0),
                        Cursor = Cursors.Hand,
                        Focusable = false,
                        AllowDrop = true,
                        BorderThickness = new Thickness(1),
                        Background = Brushes.Transparent,
                        BorderBrush = Brushes.Transparent,
                        Content = tabGrid,
                        ToolTip = label + (hasFences ? " (" + count + " çit)" : " (boş)") + " · Sağ tık: Yönet",
                        Template = MakeTabButtonTemplate()
                    };
                    b.Click += (s, e) => _app.ShowPage(pg);
                    b.MouseRightButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        ShowPageMenu(pg, b);
                    };
                    b.DragEnter += (s, e) =>
                    {
                        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                        _dragHoverPage = pg;
                        _dragPageTimer.Stop();
                        _dragPageTimer.Start();
                        b.BorderBrush = accentCyan;
                        e.Effects = DragDropEffects.Move;
                        e.Handled = true;
                    };
                    b.DragOver += (s, e) =>
                    {
                        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                        e.Effects = DragDropEffects.Move;
                        e.Handled = true;
                    };
                    b.DragLeave += (s, e) =>
                    {
                        if (_dragHoverPage == pg) { _dragHoverPage = -1; _dragPageTimer.Stop(); }
                        b.BorderBrush = Brushes.Transparent;
                    };
                    b.Drop += (s, e) =>
                    {
                        _dragHoverPage = -1;
                        _dragPageTimer.Stop();
                        if (e.Data.GetDataPresent(DataFormats.FileDrop)) { _app.ShowPage(pg); e.Handled = true; }
                    };
                    _pagesPanel.Children.Add(b);
                }
            }
            else
            {
                // 6+ sayfa olduğunda kompakt seçici: ‹  İş 1/6  ›
                var navStroke = new SolidColorBrush(Color.FromArgb(0xCC, 0xE2, 0xE8, 0xF0));
                var prevBtn = MakeActionBtn(
                    MakeVectorIcon("M 15,6 L 9,12 L 15,18", navStroke, 14, 2.0),
                    "Önceki sayfa");
                prevBtn.Width = 26;
                prevBtn.Height = 28;
                prevBtn.Click += (s, e) => _app.ShowPage((_app.Config.CurrentPage + _app.Config.PageCount - 1) % _app.Config.PageCount);
                _pagesPanel.Children.Add(prevBtn);

                int cur = _app.Config.CurrentPage;
                string curLbl = _app.Config.GetPageLabel(cur);
                string curIcon = (cur < _app.Config.PageIcons.Count && _app.Config.PageIcons[cur] != null)
                    ? _app.Config.PageIcons[cur] : "none";

                var centerGrid = new Grid { Height = 32 };
                var centerLine = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 2)
                };
                if (!string.IsNullOrWhiteSpace(curIcon) && !string.Equals(curIcon, "none", StringComparison.OrdinalIgnoreCase))
                {
                    centerLine.Children.Add(new Border
                    {
                        Margin = new Thickness(0, 0, 5, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = FenceIcons.CreateIconElement(curIcon, new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)), 13)
                    });
                }
                centerLine.Children.Add(new TextBlock
                {
                    Text = curLbl,
                    Foreground = Brushes.White,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                centerLine.Children.Add(new TextBlock
                {
                    Text = "  " + (cur + 1) + "/" + _app.Config.PageCount,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x9E, 0xCB, 0xD5, 0xE1)),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center
                });
                centerGrid.Children.Add(centerLine);
                centerGrid.Children.Add(new Border
                {
                    Width = 24,
                    Height = 2.5,
                    CornerRadius = new CornerRadius(1.25),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 1),
                    Background = accentCyan,
                    Effect = activeGlow,
                    IsHitTestVisible = false
                });

                var centerBtn = new Button
                {
                    Height = 32,
                    Margin = new Thickness(2, 0, 2, 0),
                    Padding = new Thickness(10, 0, 10, 0),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    Content = centerGrid,
                    ToolTip = "Tüm sayfaları gör · Sağ tık: Sayfayı yönet",
                    Template = MakeTabButtonTemplate()
                };
                centerBtn.Click += (s, e) => ShowAllPagesDropdown(centerBtn);
                centerBtn.MouseRightButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    ShowPageMenu(cur, centerBtn);
                };
                _pagesPanel.Children.Add(centerBtn);

                var nextBtn = MakeActionBtn(
                    MakeVectorIcon("M 9,6 L 15,12 L 9,18", navStroke, 14, 2.0),
                    "Sonraki sayfa");
                nextBtn.Width = 26;
                nextBtn.Height = 28;
                nextBtn.Click += (s, e) => _app.ShowPage((_app.Config.CurrentPage + 1) % _app.Config.PageCount);
                _pagesPanel.Children.Add(nextBtn);
            }

            RebuildPins();

            if (!IsVisible) Show();
            if (_app.Config.HudAutoPeek && !IsMouseOver && !_isDragging && _openMenuCount == 0)
                SetExpanded(false);
            else if (!_app.Config.HudAutoPeek)
                SetExpanded(true);

            PositionHud();
        }
    }

    // =====================================================================
    //  MANYETİK HİZALAMA KILAVUZ KATMANI (SNAP GUIDE OVERLAY)
    // =====================================================================
    // =========================================================================
    //  CIZEREK CIT OLUSTURMA: masaustunde sag tusla suruklenirken gorunen
    //  kesikli dikdortgen. Tiklama almaz (WS_EX_TRANSPARENT), etkinlesmez.
    // =========================================================================
    internal sealed class DrawBoxOverlay : Window
    {
        private readonly System.Windows.Shapes.Rectangle _box;
        private readonly TextBlock _hint;

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        /// <summary>Fiziksel piksel -> WPF birimi (DIP). Yuksek DPI'da sart.</summary>
        public static void ToDip(int x1, int y1, int x2, int y2,
                                 out double x, out double y, out double w, out double h)
        {
            double sx = 1.0, sy = 1.0;
            try
            {
                var src = PresentationSource.FromVisual(Application.Current.MainWindow ?? new Window());
                if (src != null && src.CompositionTarget != null)
                {
                    sx = src.CompositionTarget.TransformToDevice.M11;
                    sy = src.CompositionTarget.TransformToDevice.M22;
                }
            }
            catch { }
            if (sx <= 0) sx = 1.0;
            if (sy <= 0) sy = 1.0;
            x = Math.Min(x1, x2) / sx;
            y = Math.Min(y1, y2) / sy;
            w = Math.Abs(x2 - x1) / sx;
            h = Math.Abs(y2 - y1) / sy;
        }

        public DrawBoxOverlay()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            IsHitTestVisible = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;

            var accent = new SolidColorBrush(Color.FromArgb(0xE6, 0x38, 0xBD, 0xF8));
            _box = new System.Windows.Shapes.Rectangle
            {
                Stroke = accent,
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 5, 3 },
                Fill = new SolidColorBrush(Color.FromArgb(0x30, 0x38, 0xBD, 0xF8)),
                RadiusX = 8,
                RadiusY = 8
            };
            _hint = new TextBlock
            {
                Text = "Burada çit oluştur",
                Foreground = Brushes.White,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 8, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            var grid = new Grid();
            grid.Children.Add(_box);
            grid.Children.Add(_hint);
            Content = grid;

            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            };
        }

        public void Update(int x1, int y1, int x2, int y2)
        {
            double x, y, w, h;
            ToDip(x1, y1, x2, y2, out x, out y, out w, out h);
            if (w < 2 || h < 2) return;
            Left = x; Top = y; Width = w; Height = h;
            _hint.Visibility = (w > 150 && h > 50) ? Visibility.Visible : Visibility.Collapsed;
            if (!IsVisible) Show();
        }

        public void HideBox()
        {
            if (IsVisible) Hide();
        }
    }

    internal sealed class SnapGuideOverlay : Window
    {
        private readonly Canvas _canvas = new Canvas { IsHitTestVisible = false };
        private readonly System.Windows.Shapes.Line _vLine;
        private readonly System.Windows.Shapes.Line _hLine;
        private readonly Border _gapPill;
        private readonly TextBlock _gapText;

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        public SnapGuideOverlay()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            IsHitTestVisible = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;

            var accent = new SolidColorBrush(Color.FromArgb(0xD9, 0x38, 0xBD, 0xF8));
            _vLine = new System.Windows.Shapes.Line
            {
                Stroke = accent,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Visibility = Visibility.Collapsed
            };
            _hLine = new System.Windows.Shapes.Line
            {
                Stroke = accent,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Visibility = Visibility.Collapsed
            };
            _gapText = new TextBlock
            {
                Text = "12 px",
                Foreground = Brushes.White,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold
            };
            _gapPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x0E, 0xA5, 0xE9)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1, 6, 1),
                Child = _gapText,
                Visibility = Visibility.Collapsed
            };

            _canvas.Children.Add(_vLine);
            _canvas.Children.Add(_hLine);
            _canvas.Children.Add(_gapPill);
            Content = _canvas;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            }
            catch { }
        }

        public void ShowGuides(double? x, double? y, Rect? gapRect, string gapLabel)
        {
            double vl = SystemParameters.VirtualScreenLeft;
            double vt = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth;
            double vh = SystemParameters.VirtualScreenHeight;
            Left = vl;
            Top = vt;
            Width = vw;
            Height = vh;

            if (x.HasValue)
            {
                double lx = x.Value - vl;
                _vLine.X1 = lx; _vLine.X2 = lx;
                _vLine.Y1 = 0;  _vLine.Y2 = vh;
                _vLine.Visibility = Visibility.Visible;
            }
            else _vLine.Visibility = Visibility.Collapsed;

            if (y.HasValue)
            {
                double ly = y.Value - vt;
                _hLine.X1 = 0;  _hLine.X2 = vw;
                _hLine.Y1 = ly; _hLine.Y2 = ly;
                _hLine.Visibility = Visibility.Visible;
            }
            else _hLine.Visibility = Visibility.Collapsed;

            if (gapRect.HasValue && !string.IsNullOrEmpty(gapLabel))
            {
                var r = gapRect.Value;
                _gapText.Text = gapLabel;
                Canvas.SetLeft(_gapPill, (r.Left + r.Width / 2.0) - vl - 20);
                Canvas.SetTop(_gapPill, (r.Top + r.Height / 2.0) - vt - 10);
                _gapPill.Visibility = Visibility.Visible;
            }
            else _gapPill.Visibility = Visibility.Collapsed;

            if (!IsVisible) Show();
        }

        public void HideGuides()
        {
            if (IsVisible) Hide();
        }
    }

    // =========================================================================
    //  GERCEK WINDOWS SAG TIK MENUSU (shell context menu)
    //
    //  Explorer'in dosyalara sag tiklaninca gosterdigi menunun ta kendisi:
    //  WinRAR, 7-Zip, "Birlikte Ac", "Gonder", "Ozellikler", bulut saglayicilari...
    //  Kendi cam menumuz bunlari gosteremiyordu.
    //
    //  Akis: yol -> PIDL -> ust klasorun IShellFolder'i -> IContextMenu ->
    //  HMENU doldur -> TrackPopupMenuEx -> secilen komutu InvokeCommand ile calistir.
    //
    //  IContextMenu2/3 mesaj yonlendirmesi SART: olmazsa "7-Zip >" gibi alt
    //  menuler bos acilir, bazi uzantilar da hic cizilmez.
    //
    //  Her sey try/catch icinde; basarisiz olursa false doner ve cagiran taraf
    //  kendi cam menusunu gosterir. Yani en kotu ihtimalde eski davranis.
    // =========================================================================
    internal static class ShellMenu
    {
        private const uint CMF_NORMAL = 0x00000000;
        private const uint CMF_EXPLORE = 0x00000004;
        private const uint CMF_EXTENDEDVERBS = 0x00000100;

        private const uint TPM_RETURNCMD = 0x0100;
        private const uint TPM_RIGHTBUTTON = 0x0002;
        private const uint TPM_LEFTALIGN = 0x0000;

        private const int WM_INITMENUPOPUP = 0x0117;
        private const int WM_DRAWITEM = 0x002B;
        private const int WM_MEASUREITEM = 0x002C;
        private const int WM_MENUCHAR = 0x0120;

        private const uint CMD_FIRST = 1;
        private const uint CMD_LAST = 0x7FFF;

        private const uint GCS_VERBW = 0x00000004;

        private static Guid IID_IShellFolder = new Guid("000214E6-0000-0000-C000-000000000046");
        private static Guid IID_IContextMenu = new Guid("000214E4-0000-0000-C000-000000000046");

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("000214E6-0000-0000-C000-000000000046")]
        private interface IShellFolder
        {
            // Vtable sirasi onemli: kullanmadiklarimiz da slot isgal etmeli.
            [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
                                               ref uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);
            [PreserveSig] int EnumObjects(IntPtr hwnd, int grfFlags, out IntPtr ppenumIDList);
            [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
            [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
            [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl,
                                            ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
            [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
            [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszName,
                                        uint uFlags, out IntPtr ppidlOut);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("000214E4-0000-0000-C000-000000000046")]
        private interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
            [PreserveSig] int GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved,
                                               [MarshalAs(UnmanagedType.LPArray)] byte[] pszName, int cchMax);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("000214F4-0000-0000-C000-000000000046")]
        private interface IContextMenu2
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
            [PreserveSig] int GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved,
                                               [MarshalAs(UnmanagedType.LPArray)] byte[] pszName, int cchMax);
            [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
        private interface IContextMenu3
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
            [PreserveSig] int GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved,
                                               [MarshalAs(UnmanagedType.LPArray)] byte[] pszName, int cchMax);
            [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct CMINVOKECOMMANDINFOEX
        {
            public int cbSize;
            public int fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            [MarshalAs(UnmanagedType.LPStr)] public string lpParameters;
            [MarshalAs(UnmanagedType.LPStr)] public string lpDirectory;
            public int nShow;
            public int dwHotKey;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.LPStr)] public string lpTitle;
            public IntPtr lpVerbW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParametersW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectoryW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpTitleW;
            public int ptX;
            public int ptY;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl,
                                                     uint sfgaoIn, out uint psfgaoOut);
        [DllImport("shell32.dll")]
        private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);
        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr pv);
        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr hMenu);
        [DllImport("user32.dll")]
        private static extern int GetMenuItemCount(IntPtr hMenu);
        [DllImport("user32.dll")]
        private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint fuFlags, int x, int y,
                                                    IntPtr hwnd, IntPtr lptpm);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        // TrackPopupMenuEx calisirken gelen menu mesajlarini uzantilara ulastirmak
        // icin pencereye gecici bir kanca takilir.
        [ThreadStatic] private static IContextMenu2 _cm2;
        [ThreadStatic] private static IContextMenu3 _cm3;

        private static IntPtr MenuHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            try
            {
                if (_cm3 != null &&
                    (msg == WM_INITMENUPOPUP || msg == WM_DRAWITEM || msg == WM_MEASUREITEM || msg == WM_MENUCHAR))
                {
                    IntPtr res;
                    if (_cm3.HandleMenuMsg2((uint)msg, wParam, lParam, out res) == 0)
                    {
                        handled = true;
                        return res;
                    }
                }
                else if (_cm2 != null &&
                    (msg == WM_INITMENUPOPUP || msg == WM_DRAWITEM || msg == WM_MEASUREITEM))
                {
                    if (_cm2.HandleMenuMsg((uint)msg, wParam, lParam) == 0)
                    {
                        handled = true;
                        return IntPtr.Zero;
                    }
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        /// <summary>
        /// Verilen ogeler icin Windows'un kendi menusunu ekran koordinatlarinda acar.
        /// Butun ogeler AYNI klasorde olmali (shell boyle calisir); degilse yalnizca
        /// ilkiyle ayni klasorde olanlar gosterilir.
        /// </summary>
        /// <returns>Menu gosterildiyse true; herhangi bir aksilikte false
        /// (cagiran taraf kendi menusunu gostermeli).</returns>
        public static bool Show(Window owner, IList<string> paths, int screenX, int screenY, bool extended)
        {
            if (owner == null || paths == null || paths.Count == 0) return false;

            IntPtr hwnd = new WindowInteropHelper(owner).Handle;
            if (hwnd == IntPtr.Zero) return false;

            var pidls = new List<IntPtr>();
            IntPtr parentFolderPtr = IntPtr.Zero;
            IntPtr hmenu = IntPtr.Zero;
            IShellFolder folder = null;
            object cmObj = null;
            HwndSource src = null;

            try
            {
                // 1) Yollari PIDL'e cevir; ilkinin ust klasoru hepsi icin kullanilir.
                string firstParent = null;
                foreach (var raw in paths)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string trimmed = raw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!File.Exists(trimmed) && !Directory.Exists(trimmed)) continue;
                    string par = Path.GetDirectoryName(trimmed);
                    if (firstParent == null) firstParent = par;
                    else if (!string.Equals(firstParent, par, StringComparison.OrdinalIgnoreCase)) continue;

                    IntPtr pidl;
                    uint attrs;
                    if (SHParseDisplayName(trimmed, IntPtr.Zero, out pidl, 0, out attrs) != 0 || pidl == IntPtr.Zero)
                        continue;
                    pidls.Add(pidl);
                }
                if (pidls.Count == 0) return false;

                // 2) Ust klasorun IShellFolder'i + ogelerin goreli PIDL'leri
                var children = new IntPtr[pidls.Count];
                IntPtr childOfFirst;
                if (SHBindToParent(pidls[0], ref IID_IShellFolder, out parentFolderPtr, out childOfFirst) != 0 ||
                    parentFolderPtr == IntPtr.Zero)
                    return false;
                folder = (IShellFolder)Marshal.GetObjectForIUnknown(parentFolderPtr);
                children[0] = childOfFirst;
                for (int i = 1; i < pidls.Count; i++)
                {
                    IntPtr dummy, childN;
                    if (SHBindToParent(pidls[i], ref IID_IShellFolder, out dummy, out childN) != 0)
                        return false;
                    if (dummy != IntPtr.Zero) Marshal.Release(dummy);
                    children[i] = childN;
                }

                // 3) IContextMenu
                IntPtr pcm;
                if (folder.GetUIObjectOf(hwnd, (uint)children.Length, children,
                                         ref IID_IContextMenu, IntPtr.Zero, out pcm) != 0 || pcm == IntPtr.Zero)
                    return false;
                cmObj = Marshal.GetObjectForIUnknown(pcm);
                Marshal.Release(pcm);
                var cm = cmObj as IContextMenu;
                if (cm == null) return false;
                _cm2 = cmObj as IContextMenu2;
                _cm3 = cmObj as IContextMenu3;

                // 4) Menuyu doldur
                hmenu = CreatePopupMenu();
                if (hmenu == IntPtr.Zero) return false;
                uint flags = CMF_EXPLORE | (extended ? CMF_EXTENDEDVERBS : CMF_NORMAL);
                if (cm.QueryContextMenu(hmenu, 0, CMD_FIRST, CMD_LAST, flags) < 0) return false;
                if (GetMenuItemCount(hmenu) <= 0) return false;

                // 5) Alt menuler icin mesaj yonlendirmesini tak
                src = HwndSource.FromHwnd(hwnd);
                if (src != null) src.AddHook(MenuHook);

                SetForegroundWindow(hwnd);
                uint cmd = TrackPopupMenuEx(hmenu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_LEFTALIGN,
                                            screenX, screenY, hwnd, IntPtr.Zero);
                if (src != null) { src.RemoveHook(MenuHook); src = null; }
                _cm2 = null;
                _cm3 = null;

                if (cmd == 0) return true;   // kullanici vazgecti: menu yine de gosterildi

                // 6) Secilen komutu calistir
                var info = new CMINVOKECOMMANDINFOEX();
                info.cbSize = Marshal.SizeOf(typeof(CMINVOKECOMMANDINFOEX));
                info.fMask = 0x00004000 /* CMIC_MASK_UNICODE */ | 0x20000000 /* CMIC_MASK_PTINVOKE */;
                info.hwnd = hwnd;
                info.lpVerb = (IntPtr)(cmd - CMD_FIRST);
                info.lpVerbW = (IntPtr)(cmd - CMD_FIRST);
                info.nShow = 1; // SW_SHOWNORMAL
                info.ptX = screenX;
                info.ptY = screenY;
                cm.InvokeCommand(ref info);
                return true;
            }
            catch (Exception ex)
            {
                App.LogError(ex);
                return false;
            }
            finally
            {
                try { if (src != null) src.RemoveHook(MenuHook); } catch { }
                _cm2 = null;
                _cm3 = null;
                try { if (hmenu != IntPtr.Zero) DestroyMenu(hmenu); } catch { }
                try { if (cmObj != null) Marshal.ReleaseComObject(cmObj); } catch { }
                try { if (folder != null) Marshal.ReleaseComObject(folder); } catch { }
                try { if (parentFolderPtr != IntPtr.Zero) Marshal.Release(parentFolderPtr); } catch { }
                foreach (var p in pidls) { try { CoTaskMemFree(p); } catch { } }
            }
        }
    }
}
