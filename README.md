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

## Not

Deponun eski Python (`python_fences.py`) ve WinForms (`CSharpFences/`)
sürümleri kaldırıldı; geliştirme yalnızca `ModernFences` üzerinde sürüyor.
Eski sürümler git geçmişinde bulunabilir.
