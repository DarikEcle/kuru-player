import zipfile
for jar in [r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-exoplayer-1.7.1-classes.jar',
            r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-extractor-1.7.1-classes.jar']:
    z = zipfile.ZipFile(jar)
    print(jar)
    for n in z.namelist():
        if 'DefaultLoadControl' in n or 'MatroskaExtractor' in n:
            print('  ', n)
