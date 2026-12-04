#!/usr/bin/env bash
# Monta o pacote .deb do TRX Torrent a partir da saída do dotnet publish (linux-x64).
#   installer/linux/build-deb.sh <versão> <pasta do publish> <pasta de saída>
# Sem nada além do app: nenhum serviço, nenhum repositório apt extra, nenhum script de terceiros.
set -euo pipefail

VERSION="$1"
PUBLISH="$(realpath "$2")"
OUT="$(realpath -m "$3")"
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
NAME=trx-torrent
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

mkdir -p "$STAGE/DEBIAN" "$STAGE/opt/$NAME" "$STAGE/usr/bin" "$STAGE/usr/share/applications" \
         "$STAGE/usr/share/icons/hicolor/scalable/apps" "$STAGE/usr/share/doc/$NAME"

cp -a "$PUBLISH/." "$STAGE/opt/$NAME/"
find "$STAGE/opt/$NAME" -name '*.pdb' -delete
chmod 0755 "$STAGE/opt/$NAME/TRX"

# Script, não symlink: assim o app se vê em /opt/trx-torrent e sabe que pode se atualizar pelo .deb.
cat > "$STAGE/usr/bin/$NAME" <<'SH'
#!/bin/sh
exec /opt/trx-torrent/TRX "$@"
SH
chmod 0755 "$STAGE/usr/bin/$NAME"

install -m 0644 "$HERE/$NAME.desktop" "$STAGE/usr/share/applications/$NAME.desktop"
for size in 16 32 64 128 256 512; do
  mkdir -p "$STAGE/usr/share/icons/hicolor/${size}x${size}/apps"
  install -m 0644 "$ROOT/TRX Torrent logo/trx-icone-app-$size.png" "$STAGE/usr/share/icons/hicolor/${size}x${size}/apps/$NAME.png"
done
install -m 0644 "$ROOT/TRX Torrent logo/trx-icone-app.svg" "$STAGE/usr/share/icons/hicolor/scalable/apps/$NAME.svg"

cat > "$STAGE/usr/share/doc/$NAME/copyright" <<'TXT'
TRX Torrent
O player usa a LibVLC (VideoLAN, LGPL 2.1), instalada pelo pacote do sistema.
Ícones do Lucide (ISC).
TXT

SIZE_KB=$(du -sk "$STAGE" | cut -f1)
cat > "$STAGE/DEBIAN/control" <<CTRL
Package: $NAME
Version: ${VERSION//-/\~}
Section: net
Priority: optional
Architecture: amd64
Installed-Size: $SIZE_KB
Depends: libc6, libstdc++6, libgcc-s1, zlib1g, libssl3 | libssl3t64, libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu70, libfontconfig1, libx11-6, libice6, libsm6, libvlc5, vlc-plugin-base
Recommends: vlc-plugin-video-output, policykit-1 | pkexec
Maintainer: TRX Torrent <trx-torrent@users.noreply.github.com>
Homepage: https://github.com/${TRX_REPOSITORY:-igoreusttaquio/TRX-torrent-client}
Description: Cliente BitTorrent leve, com player embutido
 Baixa por arquivo .torrent ou link magnet (com DHT), mostra a saúde de cada
 torrent e toca vídeos enquanto baixam. Sem anúncios, sem telemetria e sem
 programas embutidos.
CTRL

cat > "$STAGE/DEBIAN/postinst" <<'SH'
#!/bin/sh
set -e
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q /usr/share/applications || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
exit 0
SH
cp "$STAGE/DEBIAN/postinst" "$STAGE/DEBIAN/postrm"
chmod 0755 "$STAGE/DEBIAN/postinst" "$STAGE/DEBIAN/postrm"

mkdir -p "$OUT"
dpkg-deb --root-owner-group --build -Zxz "$STAGE" "$OUT/${NAME}_amd64.deb"
dpkg-deb --info "$OUT/${NAME}_amd64.deb"

# Mesma coisa em .tar.gz, para quem não usa Debian/Ubuntu (atualiza à mão).
TAR_STAGE="$(mktemp -d)"
cp -a "$STAGE/opt/$NAME" "$TAR_STAGE/$NAME"
install -m 0644 "$HERE/$NAME.desktop" "$TAR_STAGE/$NAME/"
install -m 0644 "$ROOT/TRX Torrent logo/trx-icone-app-256.png" "$TAR_STAGE/$NAME/$NAME.png"
tar -C "$TAR_STAGE" -czf "$OUT/${NAME}-linux-x64.tar.gz" "$NAME"
rm -rf "$TAR_STAGE"
ls -la "$OUT"
