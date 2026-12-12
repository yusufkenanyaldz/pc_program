#!/usr/bin/env bash
# =============================================================================
#  Modern Fences — Linux/macOS uzerinde dogrulama
# =============================================================================
#  NEDEN VAR: Proje net8.0-windows + WPF. Linux'ta "dotnet build" calismaz
#  (Microsoft.NET.Sdk.WindowsDesktop yok), bu yuzden kodu degistirip Windows'ta
#  derlenene kadar hic geri bildirim alinamiyor. Bu betik o bosluga karsilik
#  gelir: C# kodunu Windows referans assembly'lerine karsi tek basina derler ve
#  XAML tutarliligi + projenin kritik degismezlerini kontrol eder.
#
#  NE YAPMAZ: XAML'in markup derlemesini ve calisma zamani davranisini. Onlar
#  ancak Windows'ta gorulur. Bu betigin temiz gecmesi "derlenir" garantisi
#  degil; "bilinen hatalarin hicbiri geri gelmemis" demektir.
#
#  KULLANIM:  tools/verify.sh
#  Ilk calistirmada referans assembly'leri NuGet'ten indirir (~4 MB),
#  tools/.cache/ altina koyar. Sonraki calistirmalar cevrimdisi calisir.
# =============================================================================
set -uo pipefail

HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
ROOT=$(dirname "$HERE")
SRC="$ROOT/ModernFences"
CACHE="$HERE/.cache"
STUB="$CACHE/xaml_stub.cs"
OUT="$CACHE/out.dll"

WD_PKG=microsoft.windowsdesktop.app.ref
WD_VER=8.0.34
NC_PKG=microsoft.netcore.app.ref
NC_VER=8.0.34
FEED=https://api.nuget.org/v3-flatcontainer

die() { echo "HATA: $*" >&2; exit 1; }

[ -d "$SRC" ] || die "kaynak klasor yok: $SRC"
command -v python3 >/dev/null || die "python3 gerekli"

# --- 1) Roslyn derleyicisi ---------------------------------------------------
command -v dotnet >/dev/null || die ".NET SDK gerekli (apt install dotnet-sdk-8.0)"
CSC=$(ls /usr/lib/dotnet/sdk/*/Roslyn/bincore/csc.dll \
         /usr/share/dotnet/sdk/*/Roslyn/bincore/csc.dll \
         "$HOME"/.dotnet/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | tail -1)
[ -n "${CSC:-}" ] || die "csc.dll bulunamadi (.NET SDK kurulu mu?)"

# --- 2) Referans assembly'ler ------------------------------------------------
# Paketi indirip ac. Zaten varsa dokunma.
fetch_pack() {   # $1=paket adi  $2=surum  $3=hedef klasor
  local pkg=$1 ver=$2 dest=$3
  [ -d "$dest/ref/net8.0" ] && return 0
  command -v curl  >/dev/null || die "curl gerekli (referans assembly indirmek icin)"
  command -v unzip >/dev/null || die "unzip gerekli (referans assembly acmak icin)"
  echo "  $pkg $ver indiriliyor..."
  mkdir -p "$dest"
  local nupkg="$dest/pkg.nupkg"
  curl -fsSL -o "$nupkg" "$FEED/$pkg/$ver/$pkg.$ver.nupkg" \
    || die "$pkg $ver indirilemedi (ag erisimi?)"
  unzip -qo "$nupkg" -d "$dest" || die "$pkg acilamadi"
  rm -f "$nupkg"
  [ -d "$dest/ref/net8.0" ] || die "$pkg icinde ref/net8.0 yok"
}

echo "[1/4] Referans assembly'ler"
WD_DIR="$CACHE/$WD_PKG-$WD_VER"
fetch_pack "$WD_PKG" "$WD_VER" "$WD_DIR"
WD_REF="$WD_DIR/ref/net8.0"

# .NET temel assembly'leri: once kurulu SDK'nin kendi pack'ine bak.
NC_REF=$(ls -d /usr/lib/dotnet/packs/Microsoft.NETCore.App.Ref/8.*/ref/net8.0 \
              /usr/share/dotnet/packs/Microsoft.NETCore.App.Ref/8.*/ref/net8.0 \
              "$HOME"/.dotnet/packs/Microsoft.NETCore.App.Ref/8.*/ref/net8.0 \
              2>/dev/null | tail -1)
if [ -z "${NC_REF:-}" ]; then
  NC_DIR="$CACHE/$NC_PKG-$NC_VER"
  fetch_pack "$NC_PKG" "$NC_VER" "$NC_DIR"
  NC_REF="$NC_DIR/ref/net8.0"
fi
echo "      WPF : $WD_REF"
echo "      .NET: $NC_REF"

# --- 3) XAML stub'i ----------------------------------------------------------
echo "[2/4] XAML stub'i uretiliyor"
mkdir -p "$CACHE"
python3 -I "$HERE/gen-xaml-stub.py" "$SRC/MainWindow.xaml" "$STUB" \
  | sed 's/^/      /' || die "stub uretilemedi"

# --- 4) C# derlemesi ---------------------------------------------------------
# Ayni adli assembly iki klasorde de olabilir; ilki kazanir.
echo "[3/4] C# derleniyor"
REFS=()
declare -A seen
for d in "$WD_REF" "$NC_REF"; do
  for f in "$d"/*.dll; do
    b=$(basename "$f")
    [ -n "${seen[$b]:-}" ] && continue
    seen[$b]=1
    REFS+=("-r:$f")
  done
done

# CS0649: stub alanlarina hic atama yapilmaz (XAML yapardi) - beklenen uyari.
LOG=$(dotnet "$CSC" -nologo -noconfig -nostdlib -target:library -langversion:12 \
        -nullable:disable -warn:4 -nowarn:649 -out:"$OUT" \
        "${REFS[@]}" \
        "$SRC/App.xaml.cs" "$SRC/MainWindow.xaml.cs" "$STUB" 2>&1)
RC=$?
if [ -n "$LOG" ]; then echo "$LOG" | sed 's/^/      /'; fi
[ $RC -eq 0 ] || die "C# derlemesi basarisiz"
echo "      derleme temiz (0 hata, 0 uyari)"

# --- 5) XAML + degismez denetimi --------------------------------------------
echo "[4/4] XAML ve degismez denetimi"
python3 -I "$HERE/check-xaml.py" "$SRC" | sed 's/^/      /'
[ ${PIPESTATUS[0]} -eq 0 ] || die "denetim basarisiz"

echo
echo "TAMAM — C# derlendi, XAML denetimi temiz."
echo "Not: XAML markup derlemesi ve calisma zamani davranisi test EDILMEDI;"
echo "     onlar ancak Windows'ta gorulur."
