# pc_program — Modern Fences

Bu depo, Windows için **Modern Fences** (WPF) masaüstü düzenleyicisini içerir.

- Proje: [`ModernFences/`](ModernFences/) — kurulum, özellikler ve kullanım
  için [ModernFences/README.md](ModernFences/README.md) dosyasına bakın.

## Hazır kurulum

Windows x64 için hazır paket: **Releases** sayfasındaki
`ModernFences-Setup-x64.exe` (veya son yapı için **Actions → Kurulum paketi**).
Self-contained olduğu için ayrıca .NET kurmak gerekmez.

## Hızlı başlangıç

```bash
cd ModernFences
dotnet run
```

Visual Studio kullanıyorsanız kökteki `ModernFences.sln` dosyasını açıp F5.
Proje yalnızca **Windows**'ta derlenir (WPF + Windows API'leri).

Windows'ta tek komutla derlemek / kurulum paketi üretmek için kökteki
`build.cmd` (`build.cmd setup`).

## Linux/macOS'ta değişiklik yapıyorsanız

WPF projesi bu sistemlerde derlenmez, bu yüzden geri bildirim almak için:

```bash
tools/verify.sh
```

C# kodunu Windows referans assembly'lerine karşı derler, XAML tutarlılığını ve
projenin kritik değişmezlerini (cam efektini öldüren ayar, CPU yakan sonsuz
animasyon, kart stilindeki dondurulmuş transform…) kontrol eder. Her maddenin
sebebi [tools/README.md](tools/README.md) içinde yazılı — bir denetimi
kaldırmadan önce okuyun. Aynı betik her push'ta CI'da da çalışır.

## Not

Deponun eski Python (`python_fences.py`) ve WinForms (`CSharpFences/`)
sürümleri kaldırıldı; geliştirme yalnızca `ModernFences` üzerinde sürüyor.
Eski sürümler git geçmişinde bulunabilir.
