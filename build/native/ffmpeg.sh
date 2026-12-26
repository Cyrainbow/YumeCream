set -eu
export PATH=/ucrt64/bin:/usr/bin
export LC_ALL=C
unset PKG_CONFIG_PATH PKG_CONFIG
export PKG_CONFIG_LIBDIR=$(cygpath -ams /ucrt64/lib/pkgconfig)
cd /ffmpeg
bash ./configure \
  --prefix=/core --cc=gcc --cxx=g++ --pkg-config=pkg-config \
  --target-os=mingw32 --arch=x86_64 --enable-shared --disable-static \
  --enable-gpl --enable-version3 --disable-autodetect \
  --enable-d3d11va --enable-dxva2 --enable-zlib --enable-libdav1d \
  --disable-network --disable-avdevice --disable-doc --disable-programs --disable-debug \
  --disable-encoders --enable-encoder=png,mjpeg,rawvideo,pcm_s16le,wrapped_avframe \
  --disable-muxers --enable-muxer=image2,image2pipe,null,rawvideo,wav \
  --extra-ldflags="-Wl,--no-insert-timestamp" > /ff-config.txt 2>&1
grep -E '^#define (CONFIG_(GPL|VERSION3|NONFREE|LIBDAV1D|D3D11VA|DXVA2)|HAVE_D3D11VA)' config.h
grep -q '^#define CONFIG_NONFREE 0' config.h
make -j"${JOBS:-12}" > /ff-build.txt 2>&1
make install > /ff-install.txt 2>&1
echo DONE