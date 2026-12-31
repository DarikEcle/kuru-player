import zipfile, os
base = r'C:\Users\Set-D\.gradle\caches\modules-2\files-2.1\androidx.media3'
out = r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes'
os.makedirs(out, exist_ok=True)
for name in ['media3-common-1.7.1.aar', 'media3-extractor-1.7.1.aar', 'media3-exoplayer-1.7.1.aar',
             'media3-decoder-1.7.1.aar', 'media3-datasource-1.7.1.aar']:
    for root, dirs, files in os.walk(base):
        for f in files:
            if f == name:
                src = os.path.join(root, f)
                print('found', src)
                with zipfile.ZipFile(src) as z:
                    z.extract('classes.jar', out)
                    os.replace(os.path.join(out, 'classes.jar'),
                               os.path.join(out, name[:-4] + '-classes.jar'))
