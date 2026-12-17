#!/usr/bin/env bash
set -euo pipefail

fail() { printf 'aktop: %s\n' "$*" >&2; exit 1; }

[[ $(id -u) == 0 ]] || fail 'Run this installer with sudo.'
script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
invoker=${SUDO_USER:-}
os=$(uname -s)
case "$os/$(uname -m)" in
    Linux/x86_64) rid=linux-x64; destination=/opt/aktop ;;
    Darwin/arm64) rid=osx-arm64; destination=/usr/local/lib/aktop ;;
    Darwin/x86_64) rid=osx-x64; destination=/usr/local/lib/aktop ;;
    *) fail "Unsupported platform: $os/$(uname -m)." ;;
esac

stage=''
build=''
backup=''
cleanup() {
    if [[ -n $backup ]]; then
        if [[ ! -e $destination && ! -L $destination && -d $backup/aktop ]]; then
            mv -- "$backup/aktop" "$destination" || return
        fi
        rm -rf -- "$backup"
    fi
    if [[ -n $stage ]]; then rm -rf -- "$stage"; fi
    if [[ -n $build ]]; then rm -rf -- "$build"; fi
}
trap cleanup EXIT

if [[ $# == 2 && $1 == --publish-dir ]]; then
    payload=$(cd -- "$2" && pwd -P)
elif [[ $# != 0 ]]; then
    fail 'Usage: sudo install.sh [--publish-dir DIRECTORY]'
elif [[ -f $script_dir/aktop ]]; then
    payload=$script_dir
else
    repo=$(dirname -- "$script_dir")
    [[ -f $repo/src/Aktop/Aktop.csproj ]] || fail 'No release binary or source checkout found.'
    [[ -n $invoker && $invoker != root ]] || fail 'Use sudo from a non-root account to publish the source.'
    build=$(mktemp -d /tmp/aktop-publish.XXXXXXXX)
    chown "$invoker" "$build"
    payload=$build/out
    sudo -H -u "$invoker" -- bash -c '
        set -e
        cd -- "$1"
        dotnet=$(command -v dotnet || printf "%s/.dotnet/dotnet" "$HOME")
        exec "$dotnet" publish src/Aktop/Aktop.csproj -c Release -r "$2" \
            -p:PublishAot=true -p:TrimmerSingleWarn=false -o "$3"
    ' bash "$repo" "$rid" "$payload"
    find "$payload" \( -name '*.dbg' -o -name '*.pdb' -o -name '*.dSYM' \) -prune -exec rm -rf {} +
fi
[[ -f $payload/aktop ]] || fail "No aktop executable in $payload."

mkdir -p -- "$(dirname -- "$destination")" /usr/local/bin
if [[ -e $destination || -L $destination ]]; then
    [[ ! -L $destination && -f $destination/aktop ]] || fail "$destination is not an aktop installation."
fi
stage=$(mktemp -d "$destination.install.XXXXXXXX")
cp -R -- "$payload/." "$stage/"
[[ -z $(find "$stage" ! -type d ! -type f -print) ]] || fail 'The published folder contains a non-regular entry.'
chown -R 0:0 "$stage"
chmod -R a-s,a-t,u=rwX,go=rX "$stage"
chmod 755 "$stage" "$stage/aktop"

if [[ $os == Linux ]]; then
    [[ -n $invoker && $invoker != root ]] || fail 'Use sudo from the account that will run aktop.'
    command -v setcap >/dev/null || fail 'setcap is required (libcap2-bin on Debian and Ubuntu).'
    group=$(id -g "$invoker")
    # The capabilities let aktop read any file, so only the installing account may run it:
    # refuse a primary group that anyone else belongs to.
    others=$( { getent passwd | awk -F: -v g="$group" '$4 == g { print $1 }'
                getent group "$group" | cut -d: -f4 | tr ',' '\n'; } | { grep -vx -e "$invoker" -e '' || true; } | sort -u | tr '\n' ' ')
    [[ -z $others ]] || fail "Your primary group also contains: $others. aktop's copy would let them read any file, so it won't be installed this way."
    chown "0:$group" "$stage/aktop"
    chmod 750 "$stage/aktop"
    # /proc/<pid>/io is readable only by its owner and passes a ptrace check, so aktop needs both.
    setcap cap_dac_read_search,cap_sys_ptrace=ep "$stage/aktop"

    # Root would hide a missing file capability. Exercise the loader as the desktop user.
    if report=$(sudo -H -u "$invoker" -- "$stage/aktop" --check 2>&1); then
        printf '%s\n' "$report"
    else
        status=$?
        printf '%s\n' "$report" >&2
        fail "The capability-enabled aktop failed to start or complete --check (exit $status). Installation stopped."
    fi
    if ! grep -Fxq 'Full access: yes (CAP_SYS_PTRACE and CAP_DAC_READ_SEARCH)' <<< "$report" ||
        ! grep -Fxq 'Secure execution: yes' <<< "$report" ||
        ! grep -Fxq 'Native graphics libraries: read' <<< "$report"; then
        fail 'The capability-enabled launch did not confirm both capabilities, secure execution and native graphics loading. Installation stopped.'
    fi
else
    # Remove only quarantine. xattr -d fails when there is no such attribute.
    if xattr -r "$stage" | grep -F 'com.apple.quarantine' >/dev/null; then
        xattr -dr com.apple.quarantine "$stage"
    fi
fi

if [[ -d $destination ]]; then
    backup=$(mktemp -d "$destination.backup.XXXXXXXX")
    mv -- "$destination" "$backup/aktop"
fi
mv -- "$stage" "$destination"
stage=''
ln -sfn -- "$destination/aktop" /usr/local/bin/aktop
printf 'Installed %s and linked /usr/local/bin/aktop.\n' "$destination"

if [[ $os == Linux ]]; then
    mkdir -p /usr/local/share/applications
    cat > /usr/local/share/applications/aktop.desktop <<'EOF'
[Desktop Entry]
Type=Application
Name=aktop
Exec=/usr/local/bin/aktop
Terminal=false
Categories=System;Monitor;
EOF
    chmod 644 /usr/local/share/applications/aktop.desktop
    printf 'Added the desktop entry and granted cap_dac_read_search,cap_sys_ptrace=ep to aktop (root:%s, mode 750).\n' "$group"
else
    cat > /usr/local/bin/aktop-admin <<'EOF'
#!/bin/sh
exec /usr/bin/sudo -k -H -- /bin/launchctl asuser "$(/usr/bin/id -u)" /usr/local/lib/aktop/aktop "$@"
EOF
    chmod 755 /usr/local/bin/aktop-admin
    printf 'Cleared quarantine and added /usr/local/bin/aktop-admin for an elevated launch.\n'
fi
