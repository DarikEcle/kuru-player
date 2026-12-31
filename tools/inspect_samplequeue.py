import subprocess
cp = (r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-exoplayer-1.7.1-classes.jar;'
      r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-common-1.7.1-classes.jar')
r = subprocess.run(['javap', '-classpath', cp, '-p', '-c', 'androidx.media3.exoplayer.source.SampleQueue'],
                   capture_output=True, text=True)
text = r.stdout
# print method signatures and any lines with 'monoton' or 'sort' or 'timestamp' logic
lines = text.splitlines()
for i, line in enumerate(lines):
    low = line.lower()
    if any(k in low for k in ['monoton', 'sort', 'largest', 'skip', 'commitSample']):
        print(i, line)
print('total lines', len(lines))
