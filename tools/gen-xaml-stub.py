# -*- coding: utf-8 -*-
"""MainWindow.xaml icindeki x:Name'lerden, XAML derleyicisinin uretecegi
kismi alanlarin yerine gecen bir C# stub'i yazar.

Linux'ta WPF derlenemiyor (Microsoft.NET.Sdk.WindowsDesktop yok), bu yuzden
C# kodu tek basina derlenir. Kod MainWindow.xaml'daki x:Name alanlarina
basvurdugu icin onlarin bir karsiligi gerekir; bu betik o karsiligi uretir.

Kullanim:  python3 -I tools/gen-xaml-stub.py <MainWindow.xaml> <cikti.cs>
"""
import re, io, sys

# x:Name tasiyan elemanlarin tam .NET tipleri.
TYPES = {
    'Border': 'System.Windows.Controls.Border',
    'Grid': 'System.Windows.Controls.Grid',
    'StackPanel': 'System.Windows.Controls.StackPanel',
    'WrapPanel': 'System.Windows.Controls.WrapPanel',
    'DockPanel': 'System.Windows.Controls.DockPanel',
    'TextBlock': 'System.Windows.Controls.TextBlock',
    'TextBox': 'System.Windows.Controls.TextBox',
    'Button': 'System.Windows.Controls.Button',
    'RadioButton': 'System.Windows.Controls.RadioButton',
    'CheckBox': 'System.Windows.Controls.CheckBox',
    'Slider': 'System.Windows.Controls.Slider',
    'ComboBox': 'System.Windows.Controls.ComboBox',
    'ListBox': 'System.Windows.Controls.ListBox',
    'ScrollViewer': 'System.Windows.Controls.ScrollViewer',
    'Image': 'System.Windows.Controls.Image',
    'Canvas': 'System.Windows.Controls.Canvas',
    'ItemsControl': 'System.Windows.Controls.ItemsControl',
    'ContentControl': 'System.Windows.Controls.ContentControl',
    'Separator': 'System.Windows.Controls.Separator',
    'ProgressBar': 'System.Windows.Controls.ProgressBar',
    'Viewbox': 'System.Windows.Controls.Viewbox',
    'Rectangle': 'System.Windows.Shapes.Rectangle',
    'Ellipse': 'System.Windows.Shapes.Ellipse',
    'Path': 'System.Windows.Shapes.Path',
    'Line': 'System.Windows.Shapes.Line',
    'Polygon': 'System.Windows.Shapes.Polygon',
    'Popup': 'System.Windows.Controls.Primitives.Popup',
    'ToggleButton': 'System.Windows.Controls.Primitives.ToggleButton',
    'Thumb': 'System.Windows.Controls.Primitives.Thumb',
    'UniformGrid': 'System.Windows.Controls.Primitives.UniformGrid',
    'RotateTransform': 'System.Windows.Media.RotateTransform',
    'ScaleTransform': 'System.Windows.Media.ScaleTransform',
    'TranslateTransform': 'System.Windows.Media.TranslateTransform',
    'SolidColorBrush': 'System.Windows.Media.SolidColorBrush',
    'ImageBrush': 'System.Windows.Media.ImageBrush',
    'LinearGradientBrush': 'System.Windows.Media.LinearGradientBrush',
}
FALLBACK = 'System.Windows.FrameworkElement'


def main():
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    xaml_path, out_path = sys.argv[1], sys.argv[2]
    s = io.open(xaml_path, encoding='utf-8').read()

    pairs = []
    # Her eleman acilisini tek tek tara; attribute degerlerindeki '>' yanlis
    # bolmesin diye tirnakli bloklar ayrica eslestirilir.
    for m in re.finditer(r'<([A-Za-z][A-Za-z0-9.]*)((?:"[^"]*"|[^>])*?)>', s):
        tag, attrs = m.group(1), m.group(2)
        nm = re.search(r'x:Name="([A-Za-z_][A-Za-z0-9_]*)"', attrs)
        if nm:
            pairs.append((tag.split('.')[-1], nm.group(1)))

    seen = set()
    lines = []
    unknown = []
    for tag, name in pairs:
        if name in seen:
            continue
        seen.add(name)
        t = TYPES.get(tag)
        if t is None:
            unknown.append((tag, name))
            t = FALLBACK
        lines.append('        internal %s %s;' % (t, name))

    io.open(out_path, 'w', encoding='utf-8').write(
        "// URETILMIS DOSYA - elle duzenleme.\n"
        "// Kaynak: ModernFences/MainWindow.xaml\n"
        "// Ureten: tools/gen-xaml-stub.py\n"
        "namespace ModernFences\n"
        "{\n"
        "    public partial class MainWindow\n"
        "    {\n"
        "%s\n"
        "        private void InitializeComponent() { }\n"
        "    }\n"
        "}\n" % '\n'.join(lines))

    print('stub: %d alan' % len(lines))
    if unknown:
        # Hata degil: tipi bilinmeyen eleman FrameworkElement sayilir. Kod o
        # alanin kendine ozgu uyesine basvuruyorsa derleme hata verir; o zaman
        # tipi yukaridaki TYPES tablosuna eklemek gerekir.
        print('  tipi bilinmeyen (FrameworkElement varsayildi):')
        for t, n in unknown:
            print('    %-22s %s' % (t, n))
    return 0


if __name__ == '__main__':
    sys.exit(main())
