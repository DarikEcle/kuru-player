"""Summarize a decoded output of AmbientMatroskaExtractor: sample count, NAL types,
non-monotonic timestamps, sample sizes, and frame-rate statistic for video track."""
import os
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LIB = os.path.join(ROOT, 'app', 'Library', 'Bee', 'Android', 'Prj', 'IL2CPP', 'Gradle', 'unityLibrary', 'libs', 'media3-classes')
GRADLE_HOME = os.environ.get('GRADLE_USER_HOME', os.path.join(os.path.expanduser('~'), '.gradle'))
GUAVA = os.path.join(GRADLE_HOME, 'caches', 'modules-2', 'files-2.1', 'com.google.guava', 'guava', '33.3.1-android', '36162b3b4e9df67dae90db62a2c54616ca42c1bd', 'guava-33.3.1-android.jar')
FA = os.path.join(GRADLE_HOME, 'caches', 'modules-2', 'files-2.1', 'com.google.guava', 'failureaccess', '1.0.2', 'c4a06a64e650562f30b7bf9aaec1bfed43aca12b', 'failureaccess-1.0.2.jar')
ANDJAR = r'C:\Program Files\Unity\Hub\Editor\6000.6.6f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platforms\android-36\android.jar'
cp = ';'.join([
    os.path.join(LIB, f) for f in [
        'media3-common-1.7.1-classes.jar',
        'media3-extractor-1.7.1-classes.jar',
        'media3-decoder-1.7.1-classes.jar',
        'media3-datasource-1.7.1-classes.jar',
        'media3-exoplayer-1.7.1-classes.jar',
        'media3-container-1.7.1-classes.jar',
    ]
]) + ';' + GUAVA + ';' + FA + ';' + ANDJAR

out_dir = os.path.join(ROOT, 'tools', 'jvmtest', 'out')
os.makedirs(out_dir, exist_ok=True)

sources = [
    os.path.join(ROOT, 'tools', 'jvmtest', 'stubs', 'android', 'util', 'Log.java'),
    os.path.join(ROOT, 'tools', 'jvmtest', 'stubs', 'android', 'util', 'SparseArray.java'),
    os.path.join(ROOT, 'tools', 'jvmtest', 'stubs', 'android', 'text', 'TextUtils.java'),
    os.path.join(ROOT, 'tools', 'jvmtest', 'ExtractorHarness.java'),
    os.path.join(ROOT, 'app', 'Assets', 'Plugins', 'Android', 'AmbientMatroskaExtractor.java'),
]
r = subprocess.run(['javac', '-nowarn', '-cp', cp, '-d', out_dir] + sources, capture_output=True, text=True)
if r.returncode != 0:
    print(r.stdout)
    print(r.stderr)
    sys.exit(1)
print('COMPILED')

run_cp = out_dir + ';' + cp
r = subprocess.run(['java', '-cp', run_cp, 'ExtractorHarness'] + sys.argv[1:], capture_output=True, text=True)
print(r.stdout)
print(r.stderr)
