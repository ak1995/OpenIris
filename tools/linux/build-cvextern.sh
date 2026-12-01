#!/usr/bin/env bash
# Builds Emgu CV's native library (libcvextern.so) against this Ubuntu's own libraries, for the portable
# (Linux) build of OpenIris.
#
# Why: the Emgu.CV.runtime.ubuntu-x64 NuGet package ships a libcvextern.so built on Ubuntu 24.04. It links
# FFmpeg 6, VTK 9.1 and HDF5 1.10, which newer Ubuntu releases (26.04: FFmpeg 8, VTK 9.5, HDF5 310) don't have,
# so it can't be loaded there. OpenCV 4.12 also needs two upstream patches for FFmpeg 8 (opencv-patches/). This build leaves out what OpenIris doesn't use (VTK, HDF5, GStreamer, GTK,
# Tesseract, FreeType, Emgu's GeoTIFF wrapper, whose bundled libgeotiff 1.4 doesn't compile with GCC 15,
# and the contrib modules) and links the system FFmpeg for video files.
#
#   tools/linux/build-cvextern.sh [BUILD_DIR]
#
# BUILD_DIR (default ~/build) gets the Emgu CV source and the build (~3 GB). The result is copied to
# native/linux-x64/libcvextern.so in this repository (not committed: see .gitignore), where the portable
# build picks it up instead of the NuGet one (source/Directory.Build.targets).
#
# Needs (Ubuntu): sudo apt install --no-install-recommends build-essential cmake pkg-config git \
#   libavcodec-dev libavformat-dev libavutil-dev libswscale-dev libv4l-dev libeigen3-dev
set -euo pipefail

EMGU_VERSION=4.12.0   # must match the Emgu.CV package version in source/Directory.Packages.props (4.12.0.x)
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
BUILD_ROOT="${1:-$HOME/build}"
SRC="$BUILD_ROOT/emgucv-$EMGU_VERSION"
OUT="$SRC/build-$(. /etc/os-release && echo "$ID$VERSION_ID")"

grep -qE "Include=\"Emgu\.CV\" Version=\"\[?${EMGU_VERSION//./\\.}\." "$REPO/source/Directory.Packages.props" \
  || { echo "Emgu.CV in source/Directory.Packages.props is not $EMGU_VERSION.x: update EMGU_VERSION here." >&2; exit 1; }

for pkg in build-essential cmake pkg-config libavcodec-dev libavformat-dev libavutil-dev libswscale-dev libv4l-dev libeigen3-dev; do
  dpkg -s "$pkg" >/dev/null 2>&1 || { echo "Missing package $pkg (see the header of this script)." >&2; exit 1; }
done

if [ ! -d "$SRC/opencv/modules" ]; then
  mkdir -p "$BUILD_ROOT"
  git clone --depth 1 --branch "$EMGU_VERSION" https://github.com/emgucv/emgucv.git "$SRC"
  git -C "$SRC" submodule update --init --depth 1 opencv     # only OpenCV itself, not contrib/VTK/HDF5/...
fi

# FFmpeg 8 (Ubuntu 26.04) removed avcodec_close and av_stream_get_side_data, which OpenCV 4.12's video I/O
# still calls. OpenCV fixed it after 4.12 (opencv/opencv PRs 27691 and 27746); apply those patches once.
for patch in "$REPO"/tools/linux/opencv-patches/*.patch; do
  if git -C "$SRC/opencv" apply --reverse --check "$patch" 2>/dev/null; then continue; fi   # already applied
  git -C "$SRC/opencv" apply "$patch" || { echo "Patch $(basename "$patch") doesn't apply." >&2; exit 1; }
  echo "Applied $(basename "$patch")"
done

mkdir -p "$OUT"
cd "$OUT"
# CMAKE_POLICY_VERSION_MINIMUM: CMake 4 refuses the old minimum versions some of OpenCV's 3rd-party code asks for.
cmake -G "Unix Makefiles" \
  -DCMAKE_POLICY_VERSION_MINIMUM=3.5 -DCMAKE_BUILD_TYPE=Release -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DCMAKE_CXX_STANDARD=17 \
  -DBUILD_SHARED_LIBS=OFF -DWITH_CUDA=OFF \
  -DEMGU_CV_WITH_TESSERACT=FALSE -DEMGU_CV_WITH_FREETYPE=FALSE -DEMGU_CV_WITH_DEPTHAI=FALSE \
  -DEMGU_CV_WITH_TIFF=OFF \
  -DWITH_VTK=OFF -DWITH_HDF5=OFF -DWITH_GSTREAMER=OFF -DWITH_GTK=OFF -DWITH_QT=OFF -DWITH_OPENVINO=OFF \
  -DWITH_FFMPEG=ON -DWITH_V4L=ON -DWITH_EIGEN=ON \
  -DBUILD_TESTS=OFF -DBUILD_PERF_TESTS=OFF -DBUILD_DOCS=OFF -DBUILD_opencv_apps=OFF -DBUILD_JAVA=OFF \
  -DBUILD_opencv_java=OFF -DBUILD_opencv_python2=OFF -DBUILD_opencv_python3=OFF -DBUILD_opencv_ts=OFF \
  -DBUILD_PNG=ON -DBUILD_JPEG=ON -DBUILD_WEBP=ON -DBUILD_TIFF=ON -DBUILD_OPENEXR=ON -DBUILD_ZLIB=ON \
  "$SRC" > configure.log 2>&1 || { tail -30 configure.log; exit 1; }
grep -q "FFMPEG: *YES" configure.log || { echo "OpenCV didn't find FFmpeg: video files wouldn't open. See $OUT/configure.log" >&2; exit 1; }

make -j"$(nproc)" cvextern > build.log 2>&1 || { grep -E "error" build.log | head -20; echo "See $OUT/build.log" >&2; exit 1; }

LIB="$SRC/libs/runtimes/ubuntu-x64/native/libcvextern.so"   # where Emgu CV puts it
[ -f "$LIB" ] || { echo "Build finished but $LIB is missing." >&2; exit 1; }
MISSING="$(ldd "$LIB" | grep 'not found' || true)"
[ -z "$MISSING" ] || { echo "libcvextern.so needs libraries this system lacks:"; echo "$MISSING"; exit 1; } >&2

mkdir -p "$REPO/native/linux-x64"
install -m 755 "$LIB" "$REPO/native/linux-x64/libcvextern.so"
echo "Built $REPO/native/linux-x64/libcvextern.so ($(du -h "$LIB" | cut -f1)). Rebuild OpenIris to use it."
