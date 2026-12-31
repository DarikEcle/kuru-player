import zipfile, re, sys

def scan_jar(path, needle, limit=80):
    out = []
    with zipfile.ZipFile(path) as z:
        for name in z.namelist():
            if not name.endswith('.class'):
                continue
            data = z.read(name)
            for m in re.finditer(rb'[ -~]{3,}', data):
                s = m.group().decode('ascii', 'replace')
                if needle.lower() in s.lower():
                    out.append((name, s))
                    if len(out) >= limit:
                        return out
    return out

jar = sys.argv[1]
for needle in sys.argv[2:]:
    print('===' , needle)
    for name, s in scan_jar(jar, needle):
        print(name, '|', s)
