# tools/ — doğrulama araçları

WPF projesi `net8.0-windows` hedefliyor, yani **Linux/macOS'ta `dotnet build`
çalışmaz** (`Microsoft.NET.Sdk.WindowsDesktop` yok). Bu da kodu değiştirip
Windows'ta derlenene kadar hiçbir geri bildirim alınamaması demek. Buradaki
araçlar o boşluğu kapatır.

```bash
tools/verify.sh
```

Yaptığı dört şey:

1. Windows referans assembly'lerini (`Microsoft.WindowsDesktop.App.Ref`)
   NuGet'ten `tools/.cache/` içine indirir — ilk çalıştırmada ~4 MB, sonrası
   çevrimdışı.
2. `MainWindow.xaml`'daki `x:Name`'lerden, XAML derleyicisinin üreteceği
   alanların yerine geçen bir C# stub'ı yazar (`gen-xaml-stub.py`).
3. `App.xaml.cs` + `MainWindow.xaml.cs`'i o referanslara karşı derler.
4. XAML tutarlılığını ve projenin kritik değişmezlerini denetler
   (`check-xaml.py`).

## Ne yakalar, ne yakalamaz

**Yakalar:** C# derleme hataları; XAML'de bozuk XML; kodda karşılığı olmayan
event handler; kodun kullandığı ama XAML'den düşmüş `x:Name`; tanımsız
`StaticResource`; ve aşağıdaki değişmezlerin ihlali.

**Yakalamaz:** XAML'in **markup derlemesini** ve çalışma zamanı davranışını.
Temiz geçmesi "derlenir" garantisi değil — *"bilinen hataların hiçbiri geri
gelmemiş"* demektir. Gerçek derleme GitHub Actions'taki Windows runner'ında
yapılır (`.github/workflows/build-installer.yml`).

## Denetlenen değişmezler ve sebepleri

Her madde bir zamanlar gerçekten yaşanmış bir hatanın nöbetçisidir. Bir
denetimi kaldırmadan önce sebebini oku; hepsi `check-xaml.py` içinde de
yazılı.

| Değişmez | Sebep |
| --- | --- |
| `AllowsTransparency="False"` | `True` pencereyi katmanlı (`WS_EX_LAYERED`) yapar; DWM blur katmanlı pencerede hiç compose etmez. Cam efekti üç sürüm boyunca bu yüzden gelmedi. Dışta köşeli / içte yuvarlak "çift köşe" görünümünün sebebi de buydu. |
| `Title`, `WindowStartupLocation="Manual"`, `MinWidth`, `MinHeight`, `FontFamily` | Arayüz yeniden yazıldığında sessizce düşüyorlar. `Manual` olmazsa çitler kayıtlı konumlarına değil ekran ortasına açılır. |
| `RootBorder` üzerinde `ClipToBounds="True"` | Yoksa içerik yuvarlak köşeden taşar. |
| `MainWindow.xaml` `Styles.xaml`'i birleştirmemeli | `App.xaml` zaten uygulama çapında birleştiriyor; ikinci birleştirme kaynakları çiftler. |
| `FenceItemCardStyle` içinde `RenderTransform` setter'ı olmamalı | Mühürlenen bir `Style`'ın Setter değeri `Freezable` ise donar ve bütün kartlar aynı örneği paylaşır; basılı tutma animasyonu çalışma zamanında istisna atar. Transform her kart için `AddCard` içinde kurulur. |
| `CopyToTempWallpaper` var, `StreamSource` yok | `StreamSource` + `IgnoreImageCache` akışa referans tuttuğu için camı öldürüyordu. Duvar kâğıdı her seferinde benzersiz bir geçici ada kopyalanıp `UriSource` ile okunur; böylece WPF'in URI önbelleği eski resmi geri vermez. |
| `ContainerVisual` kullanılıyor | `RenderTargetBitmap`, kendisine verilen kök görselin `Effect`'ini uygulamaz; bulanıklık için görsel bir kapsayıcıya alınmalı. |
| Sonsuz animasyon yok (`RepeatBehavior.Forever`, `RepeatBehavior="Forever"`) | Bu pencereler masaüstünde sürekli açık durur. Sonsuz animasyon, katmanlı bir pencerede WPF'in render döngüsünü hiç uyutmaz; uygulama boşta dururken de CPU harcar. v2.0.2'deki yüksek CPU tam olarak bundan kaynaklanıyordu. |
| `CompositionTarget.Rendering` yok | Her karede çalışır; aynı sebeple CPU yakar. |
| `ScanDesktopSlot` kullanılıyor | Z-sırası bekçisi pencere listesini tıkta **bir kez** taramalı. Her çit için ayrı ayrı taramak, saniyede onlarca süreçler-arası pencere sorgusu demekti. |

## Gereksinimler

`dotnet-sdk-8.0`, `python3`, ilk çalıştırmada `curl` + `unzip`.
Windows'ta derlemek için depo kökünde `build.cmd` var; bu klasör onun yerine
geçmez, ondan **önce** gelir.
