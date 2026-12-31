import os
import sys

path = sys.argv[1] if len(sys.argv) > 1 else os.environ.get('KURU_MVC_SAMPLE', 'sample-mvc.mkv')
data = open(path, 'rb').read(6 * 1024 * 1024)


def read_vint(buf, i, keep=False):
    b = buf[i]
    l = 0
    m = 0x80
    while l < 8 and not (b & m):
        l += 1
        m >>= 1
    if l >= 8:
        raise ValueError('vint')
    val = b if keep else b & (m - 1)
    for k in range(1, l + 1):
        val = (val << 8) | buf[i + k]
    return val, i + l + 1


idx = data.find(b'\x1f\x43\xb6\x75')
pos = idx + 4
csz, pos = read_vint(data, pos)
i = pos
end = pos + csz
count = 0
while i < end - 4 and count < 12:
    eid, j = read_vint(data, i, keep=True)
    size, k = read_vint(data, j)
    if eid == 0xA3:
        track, k2 = read_vint(data, k)
        tc = int.from_bytes(data[k2:k2 + 2], 'big', signed=True)
        flags = data[k2 + 2]
        frame = data[k2 + 3:k + size]
        nals = []
        p = 0
        while p + 4 <= len(frame):
            ln = int.from_bytes(frame[p:p + 4], 'big')
            p += 4
            if ln <= 0 or p + ln > len(frame):
                break
            nals.append((frame[p] & 0x1f, ln))
            p += ln
        from collections import Counter
        c = Counter(t for t, _ in nals)
        print(f'track={track} tc={tc} flags={flags:#x} size={size} nals_total={len(nals)} counts={dict(sorted(c.items()))}')
        count += 1
    i = k + size
