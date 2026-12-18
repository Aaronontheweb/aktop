#!/usr/bin/env bash
set -euo pipefail

if [[ $(id -u) != 0 ]]; then
    printf 'aktop: Run this uninstaller with sudo.\n' >&2
    exit 1
fi

case $(uname -s) in
    Linux)
        rm -f -- /usr/local/bin/aktop /usr/local/share/applications/aktop.desktop
        rm -rf -- /opt/aktop
        hicolor=/usr/local/share/icons/hicolor
        for size in 16 32 48 64 128 256 512; do
            rm -f -- "$hicolor/${size}x${size}/apps/aktop.png"
        done
        rm -f -- "$hicolor/scalable/apps/aktop.svg"
        if [[ -d $hicolor ]] && command -v gtk-update-icon-cache >/dev/null; then
            gtk-update-icon-cache -f -t "$hicolor"
        fi
        printf 'Removed /opt/aktop, the command link, the desktop entry and the icons.\n'
        ;;
    Darwin)
        rm -f -- /usr/local/bin/aktop /usr/local/bin/aktop-admin
        rm -rf -- /Applications/aktop.app
        printf 'Removed /Applications/aktop.app, the command link, and aktop-admin.\n'
        ;;
    *) printf 'aktop: Unsupported OS.\n' >&2; exit 1 ;;
esac
