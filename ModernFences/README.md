# Modern Fences (WPF)

Buzlu cam (blur) efektli, çok pencereli modern masaüstü düzenleyici.
Sürüklenen öğe gizli bir depoya (AppData) taşınır, masaüstünden kaybolur;
pencereden açılır, "Masaüstüne Çıkar" ile geri alınır.

## Özellikler

- 🖥️ **Masaüstüne yapışır** — diğer programların üstüne ÇIKMAZ, hep en altta
  (masaüstü widget'ı gibi durur)
- 🪟 **Çoklu bağımsız pencere** — her biri ayrı başlık/konum/boyut/içerik
- 🌫️ **Buzlu cam** arka plan (`SetWindowCompositionAttribute`)
- 🖼️ **Gerçek Windows ikonları** — exe/excel/resim/klasör (`SHGetFileInfo`),
  önbellekli
- ↔️ **Taşıma** (başlıktan) + **kenardan boyutlandırma**
- ⬍ **Aç/Kapat** (collapse) — yumuşak geçişli, daralt simgesi döner
- 🎚️ **Ayarlar** (başlığa sağ tık → Ayarlar): renk (R/G/B), şeffaflık,
  genişlik/yükseklik, **simge boyutu, köşe yuvarlaklığı, sıralama, kilit** —
  canlı önizleme
- 🖱️ **Fare ile Aç/Kapat** — pencere kapalı durur, fare üzerine gelince açılır
- 📁 **Folder Portal** — bir çiti gerçek bir klasöre bağla; içeriği canlı
  gösterilir (FileSystemWatcher), dosya taşınmaz
- 🤖 **Otomatik kurallar** — masaüstüne düşen dosyayı uzantısına/adına göre
  doğru çite taşır (sağ tık → Otomatik Kurallar…)
- 🎨 **Görsel tasarım tek sözlükte** (`Styles.xaml`) — kart, etiket, sekme,
  scrollbar ve başlık düğmesi stilleri; tüm çit pencereleri paylaşır
- 🌅 **Duvar kâğıdı geçişi** — duvar kâğıdı değişince zemin 700 ms'de
  yumuşakça yeni görüntüye geçer; değişim sürekli yoklanarak yakalanır
  (Windows Spotlight bildirim göndermiyor)
- 🖱️ **Windows'un kendi sağ tık menüsü** — çit içindeki bir öğeye sağ
  tıklayınca WinRAR, 7-Zip, "Birlikte Aç", "Özellikler", "Paylaş" gibi
  Explorer'daki menünün aynısı açılır (`IContextMenu`). Shift ile sağ tık
  genişletilmiş menüyü verir. Kapatılabilir (tepsi menüsü); kapalıyken ya da
  menü kurulamazsa uygulamanın kendi cam menüsü açılır.
- ☑️ **Çoklu seçim** — `Ctrl`+tık, `Shift`+tık, boş alanda sürükleyerek
  **kement** (lasso). Seçili öğeler topluca sürüklenir, kopyalanır, taşınır,
  silinir.
- ⌨️ **Çit içi kısayollar** — `F2` yeniden adlandır, `Delete` geri dönüşüm
  kutusu, `Shift+Delete` diskten sil, `Ctrl+C`/`Ctrl+X`/`Ctrl+V`
  kopyala/kes/yapıştır, `Ctrl+A` tümünü seç, `Esc` seçimi bırak,
  `Enter` aç
- ✏️ **Masaüstünde çizerek çit oluştur** — boş alanda **sağ tuşu basılı
  tutup sürükle**, kesikli dikdörtgen çizilir, bıraktığın yerde o boyutta
  yeni çit açılır. Varsayılan kapalı (tepsi menüsünden açılır).
- 💾 **Otomatik düzen yedeği** — ekran çözünürlüğü değişince veya monitör
  takılıp çıkarılınca düzen kendiliğinden yedeklenir (`oto-` önekli,
  son 5 tanesi tutulur); "Düzen Yedekleri…" penceresinden tek tıkla geri
  yüklenir
- ✨ **Animasyonlar** — aç/kapat, sürükleme
  katmanı, kart basılı tutma ve peek göstergesi. Hepsi tek seferlik ve
  ≤ 200 ms; sürekli/döngüsel efekt yok (pencereler masaüstünde hep açık durur)
- 🫳 **Sürükle-bırak geri bildirimi** — pencere çapında vurgulama katmanı ve
  "Buraya bırak" etiketi; yeniden dizerken hedef kart işaretlenir
- 📭 **Boş ve hata durumları** — "buraya sürükleyin" yönlendirmesi ve
  okunamayan klasör için ayrı hata katmanı
- 🔍 **Hızlı arama** — `Ctrl+Alt+Space` ile tüm çitlerdeki öğeleri ada göre
  ara; ↑ ↓ ile dolaş, Enter ile aç, Esc ile kapat (tepsi menüsünde de var)
- ☰ **Liste görünümü** — kart ızgarası yerine kompakt satırlar
  (Ayarlar → Boyut & Sıra → Liste görünümü)
- 🔢 **Öğe sayısı rozeti** — başlıkta, daraltılmışken vurgu rengine döner
- ⌨️ **Kısayollar** — `Ctrl+Alt+Space` hızlı arama · `Ctrl+Alt+H` tümünü
  gizle/göster · `Ctrl+Alt+F` öne getir (peek)
- 🔔 **Tepsi simgesi** — tümünü göster/gizle, yeni pencere, sayfa, snapshot,
  yetim öğeleri kurtar, çıkış
- 📂 **Gerçek "Klasör Seç" penceresi** (portal için)
- ↕️ **Öğeleri sürükleyerek yeniden dizme** (Ayarlar → "Elle sırala")
- 🗂️ **Sekmeler** — bir kutuda birden çok çit (sağ tık → Yeni Sekme)
- 📸 **Anlık görüntü (snapshot)** — düzeni kaydet/geri yükle (tepsi menüsü)
- 🖱️ **Masaüstüne çift tıkla hepsini gizle** (tepsi menüsünden aç)
- 🎨 **Icon Tint / Chameleon** — simgeleri tek renk yap / soluklaştır
- 📄 **Masaüstü sayfaları** — çitleri sayfalara ayır
- 🔤 **Ad-kalıbı kuralları** — `ekran*` gibi
- ✏️ **Yeniden adlandırma** — pencere başlığı + öğeler
- 🖱️ **Öğe menüsü:** Aç · Konumunu Aç · Yeniden Adlandır · Masaüstüne Çıkar ·
  Diskten Sil
- 💾 **Otomatik kayıt** — konum/boyut/başlık `config.txt`'ye (atomik + yedekli)
- 🔒 **Tek örnek** — ikinci kopya açılmaz, ayarlar birbirini ezmez
- ♻️ **Pencereleri Yenile** — tepsi menüsünde: çitler herhangi bir sebeple
  görünmez kalırsa, uygulamadan çıkmadan hepsini düzenden yeniden kurar
  (öğelere dokunmaz)
- 🩺 **Tanılama** — başlığa sağ tık → "Tanılama…" cam, köşe, bulanık zemin ve
  **arka plan yükünü** (hangi sistem kancası açık, bekçi/yoklama süreleri) tek
  ekranda gösterir; beklenmeyen hatalar `%AppData%\ModernFences\hata.log`'a yazılır

## CPU kullanımı

Bu pencereler masaüstünde sürekli açık durduğu için arka plan yükü bilinçli
olarak kısık tutulur:

- Döngüsel/sonsuz animasyon **yoktur**. Komut çubuğundaki küre sabit durur;
  canlılık yalnızca sayfa değişiminde tek seferlik bir vurguyla gelir.
  (Sonsuz animasyon, katmanlı bir pencerede WPF'in render döngüsünü hiç
  uyutmaz ve uygulama boşta dururken de CPU harcar.)
- Z-sırası bekçisi saniyede bir çalışır ve pencere listesini **tıkta bir kez**
  tarar; sonucu bütün çitler paylaşır.
- Duvar kâğıdı yoklaması (dosya tarihleri) **arka iş parçacığında** yapılır,
  5 saniyede bir; yalnızca gerçekten değiştiğinde arayüze dönülür.
- Arama dizini düzenli aralıklarla değil, **arama penceresi açılırken**
  (30 sn'den eskiyse) tazelenir.
- Sistem çapında kanca kuran iki özellik vardır: *masaüstünde tekerlekle
  sayfa çevir* ve *masaüstünde yazarak ara*. Kancalar her fare/klavye olayını
  süreçten geçirdiği için, CPU hassas bir makinede bu ikisini kapatmak
  gözle görülür fark yaratır. Hangisinin açık olduğu Tanılama'da yazar.

## Menüler nerede?

- **Başlığa sağ tık** → tüm pencere menüsü (ayarlar, portal, kurallar,
  sekmeler, sayfa, çıkış…)
- **Başlık çubuğunda düğme yoktur**: yalnızca başlık ve öğe sayısı durur.
  Bütün komutlar **başlığa sağ tıklayınca** açılan menüdedir (ara, ayarlar,
  yeniden adlandır, yeni pencere, daralt, portal, kurallar, sayfa, kaldır…)
- **Başlığa çift tıkla** daralt / genişlet
- **Çit içinde bir öğeye sağ tık** → Windows'un kendi menüsü (açıksa);
  birden fazla öğe seçiliyse toplu işlem menüsü
- **Çit içinde boş alana sağ tık** → yapıştır, tümünü seç, yenile,
  öğe klasörünü aç
- **Saatin yanındaki tepsi simgesi** → uygulama geneli komutlar

## Kurulum (hazır paket)

Kod derlemek istemiyorsan hazır paketi indir:

1. Deponun **Releases** sayfasından `ModernFences-Setup-x64.exe` dosyasını indir
   (ya da son yapı için **Actions → Kurulum paketi → Artifacts**).
2. Çalıştır. Yönetici yetkisi istemez, varsayılan olarak kullanıcı profiline kurar.
3. Kurulum sırasında "Windows açılışında başlat" kutusunu işaretleyebilirsin.

Henüz Release yoksa: **Actions → Kurulum paketi → Run workflow** → "surum"
kutusuna `v1.1.0` gibi bir etiket yazıp çalıştır; paketler derlenip o
etiketle yayımlanır. Aynı etiketi tekrar verirsen dosyalar güncellenir.

Paket **self-contained**'dir: ayrıca .NET kurmana gerek yok. Taşınabilir
kullanım için `ModernFences-portable-win-x64.zip` dosyasını bir klasöre açıp
`ModernFences.exe`'yi çalıştırman yeterli.

> Kaldırma işlemi `%AppData%\ModernFences` altındaki **dosyalarını silmez**;
> çitlerin içindeki her şey orada kalır.

## Kendin derlemek

Windows'ta, depo kökünde:

```bat
build.cmd           :: publish\ModernFences.exe üretir
build.cmd setup     :: ayrıca kurulum sihirbazını derler (Inno Setup 6 gerekir)
```

## Gereksinimler

- **Windows** (Win10/11). Uygulama Windows'a özgü API'ler kullanır.
- **.NET 8** SDK (`net8.0-windows`), WPF **ve** WinForms:
  tepsi simgesi için `System.Windows.Forms` + `System.Drawing` gerekir
  (`UseWindowsForms=true` ile gelir, ayrıca NuGet paketi gerekmez).
- `app.manifest` **gereklidir**: uygulamayı `asInvoker` olarak çalıştırır
  (yönetici olarak açılırsa Explorer'dan sürükle-bırak UIPI yüzünden engellenir)
  ve PerMonitorV2 DPI farkındalığını açar.

## Derleme ve çalıştırma

```bash
cd ModernFences
dotnet run
```

Veya kök dizindeki `ModernFences.sln` dosyasını Visual Studio ile aç, F5.

> Linux/macOS'ta derlenmez: WPF ve kullanılan tüm P/Invoke'lar Windows'a özeldir.

## Depolama

| Yol | İçerik |
| --- | --- |
| `%AppData%\ModernFences\config.txt` | Pencere düzeni, kurallar, ayarlar |
| `%AppData%\ModernFences\config.bak` | Bir önceki sürümün yedeği |
| `%AppData%\ModernFences\config.bozuk-*.txt` | Okunamayan ayar dosyasının kopyası |
| `%AppData%\ModernFences\Depo\<pencere-id>\` | Çite sürüklenen öğeler |
| `%AppData%\ModernFences\Snapshots\` | Kaydedilmiş düzen anlık görüntüleri |
| `%AppData%\ModernFences\hata.log` | Beklenmeyen hataların kaydı |

Ayar dosyası **atomik** yazılır (önce `.tmp`, sonra yer değiştirme) ve bir
önceki sürüm `config.bak` olarak saklanır. Dosya okunamazsa uygulama onu
**üzerine yazmaz**, bozuk kopyayı `config.bozuk-*.txt` olarak ayırır ve
yedekten yüklemeyi dener.

## Öğeler kaybolmaz

- Bir pencere kaldırılırsa içindeki öğeler **masaüstüne geri taşınır**.
  Bir öğe taşınamazsa (dosya açıksa) depo klasörü **silinmez** ve yolu
  ekranda gösterilir.
- Tepsi menüsündeki **"Yetim Öğeleri Kurtar"**, artık hiçbir pencereye bağlı
  olmayan depo klasörlerindeki her şeyi masaüstüne geri çıkarır.
- Farklı diskler arasında taşımada `Move` başarısız olursa otomatik olarak
  **kopyala + sil**'e düşer.
- "Uygulamadan Çık" öğeleri yerinde bırakır; bir sonraki açılışta geri gelir.

## Bilinen sınırlar

- Anlık görüntü (snapshot) yalnızca **düzeni** saklar, çitlerin içindeki
  dosyaları değil. Eski bir snapshot geri yüklenirken o sırada var olmayan
  bir çitin deposu boş görünür.
- Masaüstü kuralları yalnızca uygulama **açıkken** düşen dosyaları yakalar;
  kapalıyken birikenler için Otomatik Kurallar penceresindeki
  "Masaüstündeki mevcut dosyaları şimdi düzenle" düğmesi kullanılır.
- "Masaüstüne çift tıkla gizle" ve "sürükleyerek çit çiz" düşük seviyeli bir
  fare kancası (hook) kurar; bazı antivirüsler bunu uyarı olarak
  gösterebilir. İkisi de varsayılan kapalı.
- Windows'un kendi sağ tık menüsü **Windows 11'in kısa menüsünü değil**,
  "Diğer seçenekleri göster" ile açılan **klasik (tam) menüyü** verir —
  kabuk uzantıları (WinRAR, 7-Zip…) zaten orada durur.
- Öğeler gerçek masaüstü simgeleri değil, uygulamanın kendi kartlarıdır.
  Stardock Fences'in masaüstü simgelerini **yerinde** kutulaması, Explorer'ın
  simge listesine başka bir süreçten müdahale etmeyi gerektirir; bu
  uygulamada öğeler bunun yerine gizli depoya taşınır ya da Folder Portal ile
  gerçek bir klasör canlı gösterilir (dosya hiç taşınmaz).

## Notlar

- **Yönetici olarak çalıştırmayın** — Explorer'dan sürükle-bırak engellenir.
- Buzlu cam varsayılan `BLURBEHIND`. Daha modern acrylic için `App.xaml.cs`
  içindeki `AccentState`'i `ACCENT_ENABLE_ACRYLICBLURBEHIND` yapın (bazı
  sürümlerde siyah kutu yapabilir).
- Uygulama tepsi simgesiyle çalışır; tüm pencereler kaldırılsa bile açık
  kalır, çıkış tepsiden veya başlık menüsünden yapılır.
