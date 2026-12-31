import sys

p = sys.argv[1]
f = open(p, 'rb')
data = f.read(8 * 1024 * 1024)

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
print('cluster at', idx)
pos = idx + 4
sz, pos = read_vint(data, pos)
print('cluster size', sz, 'payload at', pos)
end = min(len(data), pos + sz)
i = pos
count = 0
while i < end and count < 12:
    eid, j = read_vint(data, i, keep=True)
    size, k = read_vint(data, j)
    if eid == 0xA3:
        track, k2 = read_vint(data, k)
        tc = int.from_bytes(data[k2:k2 + 2], 'big', signed=True)
        flags = data[k2 + 2]
        frame = data[k2 + 3:k + size]
        print('SimpleBlock track', track, 'tc', tc, 'flags', hex(flags), 'len', len(frame))
        if flags & 0x80:
            nalpos = 0
            types = []
            while nalpos + 4 <= len(frame):
                ln = int.from_bytes(frame[nalpos:nalpos + 4], 'big')
                nalpos += 4
                if ln == 0 or nalpos + ln > len(frame):
                    break
                nal = frame[nalpos:nalpos + ln]
                hdr = nal[0] & 0x1f
                info = ''
                if hdr in (7, 15):
                    info = ' sps[:16]=' + nal[:16].hex()
                    if nal[1] == 118 or nal[1] == 128:
                        info += ' MULTIVIEW'
                elif hdr == 8:
                    info = ' pps[:8]=' + nal[:8].hex()
                types.append(f'{hdr}({ln}){info}')
                nalpos += ln
            print('   nals:', ', '.join(types[:10]))
            if len(types) > 0 and (flags & 0x80):
                pass
        count += 1
        if count >= 3:
            break
    i = k + size
