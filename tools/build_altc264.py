import os, sys, subprocess, shutil, time, tempfile
sys.stdout.reconfigure(encoding='utf-8', errors='backslashreplace')

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
REPO = os.path.join(ROOT, 'third_party', 'altc264')
OUT = os.path.join(ROOT, 'app', 'Assets', 'Plugins', 'Android', 'arm64-v8a')
CARGO_HOME = os.environ.get('KURU_CARGO_HOME', os.path.join(os.path.expanduser('~'), '.cargo'))
RUSTUP_HOME = os.environ.get('KURU_RUSTUP_HOME', os.path.join(os.path.expanduser('~'), '.rustup'))
NDK = os.environ.get('ANDROID_NDK_HOME', r'C:\Program Files\Unity\Hub\Editor\6000.6.6f1\Editor\Data\PlaybackEngines\AndroidPlayer\NDK')
TMP = os.path.join(tempfile.gettempdir(), 'kuru_altc264_jni')
CARGO = os.path.join(CARGO_HOME, 'bin', 'cargo.exe')
STRIP = os.path.join(NDK, 'toolchains', 'llvm', 'prebuilt', 'windows-x86_64', 'bin', 'llvm-strip.exe')
READELF = os.path.join(NDK, 'toolchains', 'llvm', 'prebuilt', 'windows-x86_64', 'bin', 'llvm-readelf.exe')

env = os.environ.copy()
env['CARGO_HOME'] = CARGO_HOME
env['RUSTUP_HOME'] = RUSTUP_HOME
for k in list(env.keys()):
    if k.lower() == 'path':
        env[k] = os.path.join(CARGO_HOME, 'bin') + ';' + env[k]
env['ANDROID_NDK_HOME'] = NDK
env['CARGO_PROFILE_RELEASE_DEBUG'] = 'false'
env['RUSTFLAGS'] = '-C link-arg=-Wl,-z,max-page-size=16384'

os.makedirs(OUT, exist_ok=True)
if os.path.exists(TMP):
    shutil.rmtree(TMP)
os.makedirs(TMP, exist_ok=True)
cmd = [CARGO, 'ndk', '--platform', '32', '-t', 'arm64-v8a', '-o', TMP, 'build', '--release', '-p', 'altc264-capi']
print('RUN', ' '.join(cmd))
t0 = time.time()
p = subprocess.run(cmd, cwd=REPO, env=env, capture_output=True, text=True, timeout=1800, errors='replace')
print('rc', p.returncode, 'elapsed', round(time.time() - t0, 1))
print((p.stdout or '')[-1500:])
print((p.stderr or '')[-4000:])
if p.returncode != 0:
    sys.exit(p.returncode)
src = os.path.join(TMP, 'arm64-v8a', 'libaltc264.so')
dst = os.path.join(OUT, 'libaltc264.so')
if not os.path.exists(src):
    print('missing', src); sys.exit(1)
shutil.copyfile(src, dst)
try:
    subprocess.run([STRIP, '--strip-unneeded', dst], capture_output=True, text=True, errors='replace', timeout=120)
except Exception as e:
    print('strip skipped', e)
sz = os.path.getsize(dst)
print('installed', dst, sz)
r = subprocess.run([READELF, '-l', dst], capture_output=True, text=True, errors='replace')
for l in r.stdout.split('\n'):
    if 'LOAD' in l:
        print('LOAD', l.strip())
