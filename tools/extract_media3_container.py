import zipfile, os
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
GRADLE_HOME = os.environ.get('GRADLE_USER_HOME', os.path.join(os.path.expanduser('~'), '.gradle'))
base = os.path.join(GRADLE_HOME, 'caches', 'modules-2', 'files-2.1', 'androidx.media3')
out = os.path.join(ROOT, 'app', 'Library', 'Bee', 'Android', 'Prj', 'IL2CPP', 'Gradle', 'unityLibrary', 'libs', 'media3-classes')
for name in ['media3-container-1.7.1.aar']:
    for root, dirs, files in os.walk(base):
        for f in files:
            if f == name:
                with zipfile.ZipFile(os.path.join(root, f)) as z:
                    z.extract('classes.jar', out)
                    os.replace(os.path.join(out, 'classes.jar'),
                               os.path.join(out, name[:-4] + '-classes.jar'))
                    print('ok', name)
