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
        printf 'Removed /opt/aktop, the command link, and the desktop entry.\n'
        ;;
    Darwin)
        rm -f -- /usr/local/bin/aktop /usr/local/bin/aktop-admin
        rm -rf -- /usr/local/lib/aktop
        printf 'Removed /usr/local/lib/aktop, the command link, and aktop-admin.\n'
        ;;
    *) printf 'aktop: Unsupported OS.\n' >&2; exit 1 ;;
esac
