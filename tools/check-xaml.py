# -*- coding: utf-8 -*-
"""XAML tutarlilik denetimi + projenin kritik degismezleri.

Linux'ta WPF'in markup derlemesi yapilamiyor, bu yuzden XAML hatalari ancak
Windows'ta derlenirken ortaya cikiyor. Bu betik o bosluga karsilik gelir:
XAML'in gecerliligini, kod ile XAML arasindaki baglari ve daha once gercekten
canimizi yakmis hatalarin geri gelmedigini kontrol eder.

Her "DEGISMEZ" maddesi, bir zamanlar yasanmis bir hatanin nobetcisidir;
aciklamalarda neden oldugu da yazar. Eleme yapmadan once sebebini oku.

Kullanim:  python3 -I tools/check-xaml.py [proje-klasoru]
           (klasor verilmezse depo kokundeki ModernFences/ kullanilir)
"""
import re, io, sys, os
import xml.dom.minidom as minidom

ok = True


def fail(msg):
    global ok
    ok = False
    print("SORUN: " + msg)


def main():
    if len(sys.argv) > 1:
        root = sys.argv[1]
    else:
        here = os.path.dirname(os.path.abspath(__file__))
        root = os.path.join(os.path.dirname(here), 'ModernFences')
    root = root.rstrip('/\\') + os.sep

    xamls = ['MainWindow.xaml', 'Styles.xaml', 'DialogDark.xaml', 'App.xaml']
    txt = {}
    for f in xamls:
        path = root + f
        if not os.path.exists(path):
            fail("dosya yok: " + path)
            return 1
        t = io.open(path, encoding='utf-8').read()
        txt[f] = t
        try:
            minidom.parseString(t.encode('utf-8'))
        except Exception as e:
            fail(f + " gecerli XML degil: " + str(e))

    cs = ''.join(io.open(root + f, encoding='utf-8').read()
                 for f in ['App.xaml.cs', 'MainWindow.xaml.cs'])
    mw = txt['MainWindow.xaml']

    # ---------------------------------------------------------------- 1
    # XAML'deki her event handler'in kodda bir karsiligi olmali. Yoksa
    # Windows'ta markup derlemesi patlar; burada gorulmez.
    # Ad bosluktan (ya da Preview'den) sonra gelmeli: boylece IsChecked,
    # AllowDrop gibi ozellikler event sanilmaz.
    events = (r'Click|Drop|DragOver|DragEnter|DragLeave|'
              r'MouseMove|MouseDown|MouseUp|MouseEnter|MouseLeave|'
              r'MouseWheel|MouseLeftButtonDown|MouseLeftButtonUp|'
              r'MouseRightButtonDown|MouseRightButtonUp|'
              r'TextChanged|SelectionChanged|Checked|Unchecked|'
              r'Loaded|Unloaded|Closed|Closing|SizeChanged|LocationChanged|'
              r'KeyDown|KeyUp|GotFocus|LostFocus|SourceInitialized|'
              r'Activated|Deactivated|StateChanged|'
              r'DragDelta|DragStarted|DragCompleted|ScrollChanged')
    handler_re = r'\s(?:Preview)?(?:' + events + r')="([A-Za-z_]\w*)"'
    found = set(re.findall(handler_re, mw))
    for h in sorted(found):
        if not re.search(r'\bvoid\s+' + h + r'\s*\(', cs):
            fail("handler kodda yok: " + h)

    # ---------------------------------------------------------------- 2
    # Kodun bastan sona kullandigi x:Name'ler XAML'de durmali. Gemini gibi
    # bir arac MainWindow.xaml'i bastan yazdiginda bunlar sessizce dusuyor.
    names = set(re.findall(r'x:Name="(\w+)"', mw))
    watched = ['RootBorder', 'TintLayer', 'WallLayer', 'WallLayerNext',
               'BaslikYazi', 'Icerik', 'DropOverlay', 'ItemCountBadge',
               'ItemCountText', 'EmptyStatePanel', 'ErrorStatePanel',
               'ErrorMessageText', 'TabStrip', 'KartPanel', 'HeaderBar']
    for n in watched:
        if re.search(r'\b' + n + r'\b', cs) and n not in names:
            fail("kodda gecen x:Name XAML'de yok: " + n)

    # ---------------------------------------------------------------- 3
    # StaticResource anahtarlari tanimli mi (calisma zamaninda istisna atar).
    keys = set()
    for f in ['Styles.xaml', 'DialogDark.xaml', 'App.xaml']:
        keys |= set(re.findall(r'x:Key="([^"]+)"', txt[f]))
    keys |= set(re.findall(r'x:Key="([^"]+)"', mw))
    for f in ['MainWindow.xaml', 'Styles.xaml', 'DialogDark.xaml']:
        for k in set(re.findall(r'StaticResource\s+([^}\s]+)\s*\}', txt[f])):
            if k not in keys:
                fail("tanimsiz StaticResource: " + k + "  (" + f + ")")

    # ---------------------------------------------------------------- 4
    # Kodun FindResource ile aradigi anahtarlar.
    for k in set(re.findall(r'(?:TryFindResource|FindResource)\("([^"]+)"\)', cs)):
        if k not in keys:
            fail("kodun aradigi kaynak yok: " + k)

    # ---------------------------------------------------------------- 5
    # DEGISMEZ: cam efekti. AllowsTransparency="True" pencereyi katmanli
    # (WS_EX_LAYERED) yapar; DWM blur katmanli pencerede HIC compose etmez ve
    # cam tamamen kaybolur. Ayrica dista koseli / icte yuvarlak cift kose
    # gorunumunun sebebi de buydu. v1.0-v1.2 arasi uc surum bununla gitti.
    if 'AllowsTransparency="False"' not in mw:
        fail("AllowsTransparency False degil: cam efekti olur (katmanli pencere)")

    # DEGISMEZ: bu pencere ozellikleri arayuz yeniden yazildiginda dusuyor.
    # WindowStartupLocation="Manual" olmazsa citler kayitli konumlarina degil
    # ekran ortasina acilir.
    for a in ['Title="Modern Fences"', 'WindowStartupLocation="Manual"',
              'MinWidth=', 'MinHeight=', 'FontFamily=']:
        if a not in mw:
            fail("pencere ozelligi dusmus: " + a)
    if 'ClipToBounds="True"' not in mw:
        fail("RootBorder ClipToBounds dusmus (icerik yuvarlak koseden tasar)")

    # DEGISMEZ: Styles.xaml zaten App.xaml'da uygulama capinda birlestiriliyor.
    if 'Styles.xaml' in mw:
        fail("MainWindow.xaml Styles.xaml'i ikinci kez birlestiriyor")

    # DEGISMEZ: muhurlenen bir Style'in Setter degeri Freezable ise donar ve
    # butun kartlar ayni ornegi paylasir; basili tutma animasyonu calisma
    # zamaninda istisna atar. Transform her kart icin AddCard'da kurulur.
    card = re.search(r'x:Key="FenceItemCardStyle".*?</Style>', txt['Styles.xaml'], re.S)
    if card and re.search(r'<Setter\s+Property="RenderTransform', card.group(0)):
        fail("FenceItemCardStyle icinde RenderTransform setter'i var (Freezable kilidi)")

    # DEGISMEZ: duvar kagidi yukleme yolu. StreamSource/IgnoreImageCache yolu
    # akisa referans tuttugu icin cami olduruyordu (v1.4.1-v1.4.2). Dosya her
    # seferinde benzersiz bir gecici ada kopyalanip UriSource ile okunur;
    # boylece WPF'in URI onbellegi eski resmi geri vermez.
    if 'CopyToTempWallpaper' not in cs:
        fail("duvar kagidi gecici kopya yontemi yok")
    if re.search(r'\b\w+\.StreamSource\s*=', cs):
        fail("duvar kagidi yine StreamSource ile yukleniyor (cam oluyor)")

    # DEGISMEZ: RenderTargetBitmap, kendisine verilen kok gorselin Effect'ini
    # uygulamaz; bulaniklik icin gorsel bir kapsayiciya alinmali.
    if 'ContainerVisual' not in cs:
        fail("bulaniklik kapsayici gorsele alinmamis (blur uygulanmaz)")

    # ---------------------------------------------------------------- 6
    # DEGISMEZ (CPU): bu pencereler masaustunde surekli acik durur. Sonsuz
    # animasyon, katmanli bir pencerede WPF'in render dongusunu hic uyutmaz;
    # uygulama bosta dururken de surekli CPU harcar. v2.0.2'deki yuksek CPU
    # tam olarak bundan kaynaklaniyordu.
    code_only = re.sub(r'//.*', '', cs)
    code_only = re.sub(r'/\*.*?\*/', '', code_only, flags=re.S)
    if 'RepeatBehavior.Forever' in code_only:
        fail("kodda sonsuz animasyon (RepeatBehavior.Forever) var: bosta CPU")
    for f in xamls:
        if 'RepeatBehavior="Forever"' in txt[f]:
            fail("XAML'de sonsuz animasyon var: " + f)
    if 'CompositionTarget.Rendering' in code_only:
        fail("CompositionTarget.Rendering her karede calisir: CPU")

    # DEGISMEZ (CPU): z-sirasi bekcisi pencere listesini tikta BIR kez
    # taramali. Her cit icin ayri ayri taramak saniyede onlarca surecler-arasi
    # pencere sorgusu demekti.
    if 'ScanDesktopSlot' not in cs:
        fail("z-sirasi bekcisi tek gecisli taramayi (ScanDesktopSlot) kullanmiyor")

    print("Tanimli kaynak: %d | x:Name: %d | handler: %d"
          % (len(keys), len(names), len(found)))
    print("SONUC: " + ("TEMIZ" if ok else "SORUN VAR"))
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
