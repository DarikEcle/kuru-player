import os, zipfile, re, sys

lib = r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes'
for f in os.listdir(lib):
    if not f.endswith('.jar'):
        continue
    path = os.path.join(lib, f)
    with zipfile.ZipFile(path) as z:
        for name in z.namelist():
            if name.endswith('.class'):
                data = z.read(name)
                for m in re.finditer(rb'[ -~]{12,}', data):
                    s = m.group().decode('ascii', 'replace')
                    low = s.lower()
                    if any(k in low for k in ['monotonic', 'timestamp', 'reorder', 'frame rate', 'fps']):
                        print(f, name, '|', s)
