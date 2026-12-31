import subprocess
cp = (r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-extractor-1.7.1-classes.jar')
r = subprocess.run(['javap', '-classpath', cp, '-p', '-c', 'androidx.media3.extractor.mkv.MatroskaExtractor'], capture_output=True, text=True)
lines = r.stdout.splitlines()
for i, l in enumerate(lines):
    if 'STEREO_MODE' in l or '20483' in l:
        print(i, l)
