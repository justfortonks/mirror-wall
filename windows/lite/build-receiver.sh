#!/usr/bin/env bash
# MSYS2 UCRT64. See the lite-receiver job in windows.yml for the build packages.
set -euo pipefail
[[ ${MSYSTEM:-} == UCRT64 ]] || { echo "Run in MSYS2 UCRT64" >&2; exit 1; }
export LC_ALL=C

here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
out="$repo/windows/receiver/out-lite"
mkdir -p "$here/obj"
work=$(mktemp -d "$here/obj/receiver.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
stage="$work/out"
plugins="$stage/lib/gstreamer-1.0"
mkdir -p "$plugins" "$stage/licenses"

uxplay=ec203121355220dd90278a369eeabb0b8ba4f14a
version=9.0.3
sha256=ca9648b3add91f598ae8fecdddc18d8e58adc210efff22fd14a3ed39664aa7da
cd "$work"
curl -fLSs --retry 3 "https://ffmpeg.org/releases/ffmpeg-$version.tar.xz" -o ffmpeg.tar.xz
echo "$sha256  ffmpeg.tar.xz" | sha256sum -c -
tar -xJf ffmpeg.tar.xz
cd "ffmpeg-$version"
# mfenc.c uses AVD3D11VADeviceContext even with the recorder's CPU-backed NV12
# frames. Keep D3D11VA available, with no extra decoders or hardware accelerators.
./configure --disable-everything --disable-autodetect --disable-network \
    --disable-programs --disable-doc --disable-debug --disable-static --enable-shared \
    --disable-avdevice --disable-avfilter --disable-swresample --enable-swscale \
    --enable-avcodec --enable-avformat --enable-decoder=h264 --enable-parser=h264 \
    --enable-mediafoundation --enable-d3d11va --enable-encoder=h264_mf \
    --enable-muxer=mp4 --enable-protocol=file --enable-bsf=extract_extradata,h264_mp4toannexb \
    --disable-pthreads --enable-w32threads --extra-ldflags=-static-libgcc
for feature in H264_DECODER H264_PARSER H264_MF_ENCODER MP4_MUXER FILE_PROTOCOL; do
    grep -qx "#define CONFIG_${feature} 1" config_components.h || {
        echo "FFmpeg configuration lost $feature" >&2; exit 1;
    }
done
grep -qx '#define CONFIG_D3D11VA 1' config.h
grep -qx '#define CONFIG_GPL 0' config.h
grep -qx '#define CONFIG_NONFREE 0' config.h
make -j"$(nproc)"
cp libavcodec/avcodec-63.dll libavformat/avformat-63.dll libavutil/avutil-61.dll libswscale/swscale-10.dll "$stage/"
cp COPYING.LGPLv2.1 "$stage/licenses/FFmpeg-LGPL-2.1.txt"

git init -q "$work/UxPlay"
cd "$work/UxPlay"
git fetch -q --depth 1 https://github.com/FDH2/UxPlay.git "$uxplay"
git checkout -q FETCH_HEAD
for patch in uxplay-latency-report uxplay-frame-timestamps uxplay-quiet-crash uxplay-stuck-stop-flag uxplay-video-counts; do
    git apply "$repo/patches/$patch.patch"
done
git apply "$repo/windows/receiver/uxplay-windows.patch"
git apply "$here/uxplay-rtp.patch"
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DNO_MARCH_NATIVE=ON
cmake --build build
cp build/uxplay.exe "$stage/"
cp LICENSE "$stage/UxPlay-LICENSE.txt"
cp lib/llhttp/LICENSE-MIT "$stage/licenses/llhttp-MIT.txt"
cp lib/playfair/LICENSE.md "$stage/licenses/PlayFair-GPL.txt"
cp "$here/uxplay-rtp.patch" "$stage/licenses/"
printf 'UxPlay %s with Windows and Lite patches\nFFmpeg %s SHA256 %s\n' "$uxplay" "$version" "$sha256" > "$stage/VERSION.txt"

# Record the actual owners before stripping. Never resolve a dependency from
# the MSYS2 FFmpeg packages, including ones pulled in by build-time tools.
bundle() {
    cp "$1" "$2/"
    pacman -Qqo "$1" >> "$work/owners"
}
bundle /ucrt64/libexec/gstreamer-1.0/gst-plugin-scanner.exe "$stage"
for name in app coreelements videoparsersbad rtp udp; do
    bundle "/ucrt64/lib/gstreamer-1.0/libgst$name.dll" "$plugins"
done

# Follow PE imports recursively, including those of plugins loaded at runtime.
# Check the staged DLLs first so avformat always resolves our own avcodec.
queue=("$stage"/*.exe "$stage"/*.dll "$plugins"/*.dll)
for ((i=0; i<${#queue[@]}; i++)); do
    objdump -p "${queue[i]}" | awk '/DLL Name:/ {sub(/\r$/, "", $3); print $3}' > "$work/imports"
    while read -r dll; do
        [[ -f "$stage/$dll" ]] && continue
        [[ -f "/ucrt64/bin/$dll" ]] || continue # Windows imports are checked by the isolated smoke test
        case "${dll,,}" in
            avcodec-*|avdevice-*|avfilter-*|avformat-*|avutil-*|swresample-*|swscale-*)
                echo "Unexpected FFmpeg dependency $dll" >&2; exit 1 ;;
        esac
        bundle "/ucrt64/bin/$dll" "$stage"
        queue+=("$stage/$dll")
    done < "$work/imports"
done
strip --strip-unneeded "${queue[@]}"

sort -u "$work/owners" | xargs pacman -Q > "$stage/licenses/packages.txt"
while read -r package revision; do
    # Include licences even when the package uses a different directory name.
    pacman -Qlq "$package" > "$work/files"
    while read -r source; do
        [[ $source == /ucrt64/share/licenses/* && -f $source ]] || continue
        target="$stage/licenses/${source#/ucrt64/share/licenses/}"
        mkdir -p "$(dirname "$target")"
        cp "$source" "$target"
    done < "$work/files"
    printf '%s %s\n' "$package" "$revision"
    pacman -Qi "$package" | grep '^Licenses'
    echo "https://packages.msys2.org/packages/$package"
done < "$stage/licenses/packages.txt" > "$stage/licenses/sources.txt"
# Some MSYS2 split packages omit the common licence texts.
cp -R /ucrt64/share/licenses/gcc "$stage/licenses/"
cp "$work/ffmpeg-$version/COPYING.LGPLv2.1" "$stage/licenses/GStreamer-libplist-LGPL-2.1.txt"
cp "$work/ffmpeg-$version/COPYING.GPLv2" "$stage/licenses/GPL-2.0.txt"
cd "$here"
rm -rf "$out"
mv "$stage" "$out"
du -sh "$out"
