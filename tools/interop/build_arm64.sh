#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Build Unity-Technologies/mono on non-root x86_64 Ubuntu. Keep all writes local.
set -euo pipefail
if [[ $EUID == 0 || $(uname -m) != x86_64 ]]; then
    echo "Run as a non-root user on x86_64 Linux." >&2
    exit 2
fi
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)
cache="$root/.local/unitymono2019"
out="$cache"

# Sourcing the recipe lets other local builds share the same toolchain and patches.
prepare_toolchain() {
    mkdir -p "$cache" "$out"
    build_dir=$(mktemp -d /tmp/openksp.XXXXXXXX)
    readonly build_dir
    export HOME="$build_dir"
    cd "$HOME"
    echo "Build workspace $HOME"
    cleanup_build() {
        [[ $BASHPID == $$ ]] || return 0
        if [[ $build_dir =~ ^/tmp/openksp\.[a-zA-Z0-9]{8}$ && -O $build_dir &&
              ! -L $build_dir && $(realpath "$build_dir") == "$build_dir" ]]; then
            cd "$root" && rm -rf --one-file-system -- "$build_dir"
        fi
    }
    trap cleanup_build EXIT
    export LANG=C LC_ALL=C PATH=/usr/bin:/bin
    jobs=8

    download() {
        local name=$1 url=$2 hash=$3
        if [[ ! -f "$cache/$name" ]]; then
            curl --retry 3 -fsSL "$url" -o "$name.part"
            printf '%s  %s\n' "$hash" "$name.part" | sha256sum -c -
            cp "$name.part" "$cache/$name"
        fi
        printf '%s  %s\n' "$hash" "$cache/$name" | sha256sum -c -
    }
    repos=https://codeload.github.com/Unity-Technologies
    download mono.tgz "$repos/mono/tar.gz/5c72e2513122ba54eb1dcaef03df123ca1a2809b" \
        2025cd70de014d68ea2e131640207b592ed724fd4f4d5f576681787cbdd0aaf9
    download bdwgc.tgz "$repos/bdwgc/tar.gz/f19e5f4d2ad311c6d2c7126e40873714f184890e" \
        f29870a8ffa367ba8bce2bb9deae7bbae296e017facf73e2a67966622fe37c10
    download libatomic_ops.tgz "$repos/libatomic_ops/tar.gz/46722271b57ce1dccf8440cd53fe894ed355c282" \
        a925e418f08375e25db69287b117d722dbbed8df1f85b7ce1f541cd1d3bae836
    download ndk.zip https://dl.google.com/android/repository/android-ndk-r19c-linux-x86_64.zip \
        4c62514ec9c2309315fd84da6d52465651cdb68605058f231f1e480fcf2692e1

    # Minimal Ubuntu 26.04 WSL has no host toolchain. Query the system's signed
    # package index without installing packages or invoking maintainer scripts.
    if ! command -v automake >/dev/null || ! command -v libtoolize >/dev/null; then
        mkdir -p apt-tools local
        python3 - "$cache/apt-tools" <<'PY'
from concurrent.futures import ThreadPoolExecutor
import hashlib
from pathlib import Path
import shlex
import subprocess
import sys
import tempfile

cache = Path(sys.argv[1])
cache.mkdir(exist_ok=True)

names = """autoconf automake autotools-dev bison flex gettext gettext-base
libgomp1 libltdl-dev libltdl7 libpkgconf7 libtool libtool-bin libxml2-16 m4
make pkg-config pkgconf pkgconf-bin unzip""".split()
index = subprocess.check_output(["apt-get", "--print-uris", "download", *names], text=True)
Path("packages.txt").write_text(index)

def fetch(row):
    url, name, size, checksum = shlex.split(row)
    if Path(name).name != name or not name.endswith(".deb"):
        raise ValueError(f"Unexpected package name {name}")
    file = Path("apt-tools") / name
    kind, digest = checksum.split(":")
    cached = cache / name

    def valid(data):
        return len(data) == int(size) and hashlib.new(kind.lower(), data).hexdigest() == digest

    if cached.is_file() and not cached.is_symlink():
        content = cached.read_bytes()
        if valid(content):
            file.write_bytes(content)
            return file
    subprocess.run(["curl", "--retry", "3", "--retry-all-errors", "-fsSL",
                    url.replace("http://", "https://"), "-o", file], check=True)
    content = file.read_bytes()
    if not valid(content):
        raise ValueError(f"Unexpected package {name}")
    with tempfile.NamedTemporaryFile(dir=cache, delete=False) as tmp:
        tmp.write(content)
    Path(tmp.name).replace(cached)
    return file

with ThreadPoolExecutor(6) as pool:
    for file in pool.map(fetch, index.splitlines()):
        subprocess.run(["dpkg-deb", "-x", file, "local"], check=True)
PY
        prefix="$HOME/local/usr"
        export PATH="$prefix/bin:$PATH" LD_LIBRARY_PATH="$prefix/lib/x86_64-linux-gnu"
        export BISON_PKGDATADIR="$prefix/share/bison" M4="$prefix/bin/m4"
        (
            cd "$prefix"
            ln -s automake-1.18 bin/automake
            ln -s aclocal-1.18 bin/aclocal
            sed -i "s|/usr/share|$prefix/share|g;s|/usr/bin/auto|$prefix/bin/auto|g;s|/usr/bin/m4|$prefix/bin/m4|g" \
              bin/{automake-1.18,aclocal-1.18,autoconf,autoheader,autom4te,libtoolize,autoreconf} \
              share/automake-1.18/Automake/Config.pm share/autoconf/autom4te.cfg
        )
    fi
    mkdir -p bin source
    ln -s "$(command -v python3)" bin/python
    export PATH="$HOME/bin:$PATH"
    unzip -q "$cache/ndk.zip" 'android-ndk-r19c/toolchains/llvm/prebuilt/linux-x86_64/*' 'android-ndk-r19c/source.properties'
    export NDK="$HOME/android-ndk-r19c/toolchains/llvm/prebuilt/linux-x86_64"
    export PATH="$PATH:$NDK/bin"
    tar -xzf "$cache/mono.tgz" --strip-components=1 -C source
    tar -xzf "$cache/bdwgc.tgz" --strip-components=1 -C source/external/bdwgc
    tar -xzf "$cache/libatomic_ops.tgz" --strip-components=1 -C source/external/bdwgc/libatomic_ops
    (
        cd source
        # This subshell is followed by ||, so errexit alone cannot enforce patch success.
        for fix in android-exact-file android-arm64-imt android-arm64-rgctx android-actions; do
            tr -d '\r' < "$root/tools/interop/$fix.patch" | patch --batch -p1 --fuzz=0 || exit 1
        done
        # Unified NDK headers declare SIGRTMIN and SIGRTMAX in signal.h for API 24.
        sed -i 's|#include <android/legacy_signal_inlines.h>|#include <signal.h>|' configure.ac
        (cd external/bdwgc/libatomic_ops && bash autogen.sh)
        NOCONFIGURE=1 bash autogen.sh
        test -x external/bdwgc/configure
    ) >autogen.log 2>&1 || { tail -40 autogen.log; exit 1; }
}

# Arguments: target CPU, collector, ABI directory, build support libraries, install headers.
compile() (
    set -euo pipefail
    machine=$1
    gc=$2
    abi=$3
    support=$4
    headers=$5
    triple=$machine-linux-android
    label=$machine-$gc
    mkdir -p "build-$label" "$HOME/lib/$abi"
    cd "build-$label"
    trap 'tail -n20 ./*.log >&2' ERR
    export CC="$NDK/bin/${triple}24-clang" CXX="$NDK/bin/${triple}24-clang++"
    export CPP="$CC -E" CXXCPP="$CXX -E"
    for tool in ar as ranlib ld strip objdump nm; do export "${tool^^}=$NDK/bin/$triple-$tool"; done
    export CFLAGS="-O2 -g -fPIC -fstack-protector -DANDROID -DANDROID64 -DPLATFORM_ANDROID -DLINUX -DMONODROID=1 -D_POSIX_PATH_MAX=256 -DS_IWRITE=S_IWUSR -DL_cuserid=9 -ffunction-sections -fdata-sections"
    config=(--disable-bdwgc --with-sgen=yes)
    if [[ $gc == bdwgc ]]; then
        CFLAGS="$CFLAGS -DLARGE_CONFIG"
        config=(--with-sgen=no)
    fi
    export CXXFLAGS="$CFLAGS"
    export LDFLAGS="-Wl,--no-undefined,--gc-sections,-z,now,-z,relro,-z,noexecstack,-z,max-page-size=16384 -ldl -lm -llog -lc"
    export mono_cv_uscore=yes ac_cv_func_sched_getaffinity=no ac_cv_func_sched_setaffinity=no
    "$HOME/source/configure" --host="$triple" --build=x86_64-pc-linux-gnu --prefix="$HOME/dist-$label" \
        --disable-boehm "${config[@]}" --disable-executables --disable-mcs-build \
        --disable-nls --disable-btls --with-sigaltstack=yes --with-tls=pthread --without-ikvm-native \
        --enable-minimal=interpreter --disable-maintainer-mode --with-large-heap=yes >configure.log 2>&1
    grep -q '^#define MONO_CORLIB_VERSION 1051100001$' config.h
    if [[ $gc == bdwgc ]]; then
        make -j"$jobs" -C external/bdwgc libgc-static.la >bdw.log 2>&1
    fi
    # Autoconf's default profiler dependency is the legacy libmonoboehm.
    lib="libmono$gc-2.0"
    make -j"$jobs" -C mono LIBMONO_LA="$lib.la" >build.log 2>&1
    files=("mono/mini/.libs/$lib.so")
    if [[ $support == yes ]]; then
        make -j"$jobs" -C support >support.log 2>&1
        files+=(support/.libs/libMonoPosixHelper.so support/.libs/libMonoSupportW.so)
    fi
    if [[ $headers == yes ]]; then
        # Only install the public embedding headers. The profiler's install
        # target would try to link an unrelated legacy garbage collector.
        make -j"$jobs" -C mono SUBDIRS="utils cil metadata mini" LIBMONO_LA="$lib.la" install-data >install.log 2>&1
    fi
    if [[ $machine == aarch64 ]]; then
        # The legacy ARM64 BFD linker's local .dynsym entries fail NDK 27 linking.
        make -C mono/mini V=1 CC="$CC -fuse-ld=lld" -W libmini.la "$lib.la" >relink.log 2>&1
        if [[ $support == yes ]]; then
            make -C support V=1 CC="$CC -fuse-ld=lld" -W dirent.lo -W supportw.lo >relinksupport.log 2>&1
        fi
    fi
    for file in "${files[@]}"; do
        mkdir -p "$out/symbols/$abi"
        cp "$file" "$out/symbols/$abi/"
        "$STRIP" --strip-unneeded -o "$HOME/lib/$abi/$(basename "$file")" "$file"
    done
    echo "Compiled $label"
)

publish_runtime() {
    mkdir -p "$out/licenses" "$out/logs"
    cp source/{LICENSE,COPYING.LIB,PATENTS.TXT} "$out/licenses/"
    cp source/external/bdwgc/README.md "$out/licenses/BDWGC.md"
    cp source/external/bdwgc/libatomic_ops/doc/LICENSING.txt "$out/licenses/LIBATOMIC_OPS.txt"
    cp autogen.log "$out/logs/"
    if [[ -f packages.txt ]]; then cp packages.txt "$out/logs/"; fi
    for dir in build-*; do
        mkdir -p "$out/logs/$dir"
        cp "$dir"/*.log "$dir/config.h" "$out/logs/$dir/"
    done
}

if [[ "${BASH_SOURCE[0]}" == "$0" ]]; then
    prepare_toolchain
    compile aarch64 bdwgc arm64-v8a yes yes
    cp -r lib/arm64-v8a dist-aarch64-bdwgc/include "$out/"
    publish_runtime
    (cd "$out" && sha256sum arm64-v8a/*.so | tee logs/SHA256SUMS)
fi
