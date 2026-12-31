import os
import subprocess
import sys
import tempfile

sys.stdout.reconfigure(encoding='utf-8', errors='backslashreplace')

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
NDK = os.environ.get(
    'ANDROID_NDK_HOME',
    r'C:\Program Files\Unity\Hub\Editor\6000.6.6f1\Editor\Data\PlaybackEngines\AndroidPlayer\NDK')
FFMPEG = os.environ.get(
    'KURU_FFMPEG_MASTER_SRC',
    os.path.join(os.environ.get('TEMP', tempfile.gettempdir()), 'kuru_ffmpeg_master'))
CC = os.path.join(NDK, 'toolchains', 'llvm', 'prebuilt', 'windows-x86_64', 'bin',
                  'aarch64-linux-android32-clang++.cmd')
OUT = os.path.join(ROOT, 'app', 'Assets', 'Plugins', 'Android', 'arm64-v8a', 'libambient_hevc.so')

# FFmpeg master (9.1.git snapshot) static HEVC decoder. Built for arm64-v8a
# with --disable-everything --enable-decoder=hevc --enable-parser=hevc
# --enable-version3 --enable-gpl --disable-shared --enable-static --enable-pic.
FF = FFMPEG.replace('\\', '/')
args = [
    CC, '-std=c++17', '-O2', '-fPIC', '-shared', '-fvisibility=hidden',
    '-ffunction-sections', '-fdata-sections', '-static-libstdc++',
    '-I', FF,
    os.path.join(ROOT, 'app', 'native', 'ambient_hevc.cpp'),
    FF + '/libavcodec/libavcodec.a',
    FF + '/libavutil/libavutil.a',
    '-Wl,--exclude-libs,ALL', '-Wl,--gc-sections',
    '-lGLESv3', '-landroid', '-llog', '-lm', '-ldl', '-pthread',
    '-Wl,-z,max-page-size=16384',
    '-o', OUT.replace('\\', '/'),
]
r = subprocess.run(args, capture_output=True, text=True, timeout=300, errors='replace')
print('rc', r.returncode)
out = (r.stdout or '') + (r.stderr or '')
if out.strip():
    print(out[:8000])
if r.returncode == 0:
    print('built', OUT, os.path.getsize(OUT))
