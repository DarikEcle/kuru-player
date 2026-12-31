import os
import subprocess
import sys

sys.stdout.reconfigure(encoding='utf-8', errors='backslashreplace')

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
NDK = os.environ.get(
    'ANDROID_NDK_HOME',
    r'C:\Program Files\Unity\Hub\Editor\6000.6.6f1\Editor\Data\PlaybackEngines\AndroidPlayer\NDK')
CC = os.path.join(NDK, 'toolchains', 'llvm', 'prebuilt', 'windows-x86_64', 'bin',
                  'aarch64-linux-android32-clang++.cmd')
OUT = os.path.join(ROOT, 'app', 'Assets', 'Plugins', 'Android', 'arm64-v8a', 'libtinyasr_bridge.so')
TINY = os.path.join(ROOT, 'app', 'native', 'tinyasr')

args = [
    CC, '-std=c++17', '-O2', '-fPIC', '-shared', '-fvisibility=hidden',
    '-ffunction-sections', '-fdata-sections', '-static-libstdc++',
    '-I', os.path.join(TINY, 'include'),
    os.path.join(ROOT, 'app', 'native', 'tinyasr_jni.cpp'),
    os.path.join(TINY, 'libtinyasr.a'),
    '-Wl,--exclude-libs,ALL', '-Wl,--gc-sections',
    '-landroid', '-llog', '-lm', '-ldl', '-pthread',
    '-Wl,-z,max-page-size=16384',
    '-o', OUT.replace('\\', '/'),
]
r = subprocess.run(args, capture_output=True, text=True, timeout=300, errors='replace')
print('rc', r.returncode)
out = (r.stdout or '') + (r.stderr or '')
if out.strip():
    print(out[:12000])
if r.returncode == 0:
    print('built', OUT, os.path.getsize(OUT))
