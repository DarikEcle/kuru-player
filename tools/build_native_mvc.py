import os, sys, subprocess
sys.stdout.reconfigure(encoding='utf-8', errors='backslashreplace')
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
NDK = os.environ.get('ANDROID_NDK_HOME', r'C:\Program Files\Unity\Hub\Editor\6000.6.6f1\Editor\Data\PlaybackEngines\AndroidPlayer\NDK')
CC = os.path.join(NDK, 'toolchains', 'llvm', 'prebuilt', 'windows-x86_64', 'bin', 'aarch64-linux-android32-clang++.cmd')
OUT = os.path.join(ROOT, 'app', 'Assets', 'Plugins', 'Android', 'arm64-v8a', 'libambient_mvc.so')
args = [CC, '-std=c++17', '-O2', '-fPIC', '-shared',
        '-I', os.path.join(ROOT, 'third_party', 'altc264', 'crates', 'altc264-capi', 'include'),
        '-L', os.path.dirname(OUT),
        os.path.join(ROOT, 'app', 'native', 'ambient_mvc.cpp'),
        '-laltc264', '-lGLESv3', '-lEGL', '-llog',
        '-Wl,-z,max-page-size=16384', '-o', OUT]
r = subprocess.run(['cmd', '/c'] + args, capture_output=True, text=True, timeout=180, errors='replace')
print('rc', r.returncode)
print((r.stdout or '') + (r.stderr or ''))
if r.returncode == 0:
    print('built', OUT, os.path.getsize(OUT))
