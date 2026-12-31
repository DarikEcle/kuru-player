import zipfile, os
lib = r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes'
for f in os.listdir(lib):
    if not f.endswith('.jar'): continue
    z = zipfile.ZipFile(os.path.join(lib, f))
    for n in z.namelist():
        if 'SampleQueue' in n or 'ProgressiveMedia' in n or 'TimestampAdjuster' in n:
            print(f, '|', n)
