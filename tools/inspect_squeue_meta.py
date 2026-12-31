import subprocess
cp = (r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-exoplayer-1.7.1-classes.jar;'
      r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-common-1.7.1-classes.jar')
r = subprocess.run(['javap', '-classpath', cp, '-p', '-c', 'androidx.media3.exoplayer.source.SampleQueue'],
                   capture_output=True, text=True)
lines = r.stdout.splitlines()
# find method sampleMetadata
start = None
for i, l in enumerate(lines):
    if 'sampleMetadata(long, int, int, int,' in l:
        start = i
        break
print('\n'.join(lines[start:start + 220]) if start else 'not found')
