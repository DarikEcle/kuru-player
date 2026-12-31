import sys

p = sys.argv[1]
f = open(p, 'rb')
data = f.read(4 * 1024 * 1024)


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
sz, pos = read_vint(data, pos)
i = pos
blocks = 0
while blocks < 8 and i < len(data) - 8:
    eid, j = read_vint(data, i, keep=True)
    try:
        size, k = read_vint(data, j)
    except Exception:
        break
    if eid == 0xA3:
        track, k2 = read_vint(data, k)
        tc = int.from_bytes(data[k2:k2 + 2], 'big', signed=True)
        flags = data[k2 + 2]
        frame = data[k2 + 3:k + size]
        print('Block track', track, 'tc', tc, 'flags', hex(flags), 'len', len(frame))
        if track == 1:
            nalpos = 0
            stat = {}
            order = []
            while nalpos + 4 <= len(frame):
                ln = int.from_bytes(frame[nalpos:nalpos + 4], 'big')
                nalpos += 4
                if ln == 0 or nalpos + ln > len(frame):
                    print('   bad nal at', nalpos, 'remaining', len(frame) - nalpos)
                    break
                nal = frame[nalpos:nalpos + ln]
                hdr = nal[0] & 0x1f
                stat[hdr] = stat.get(hdr, 0) + 1
                if hdr in (7, 15, 13, 8):
                    order.append((hdr, ln, nal[:24].hex()))
                nalpos += ln
            print('   nal counts:', sorted(stat.items()))
            for o in order[:12]:
                print('   hdr', o[0], 'len', o[1], o[2])
        blocks += 1
    i = k + size
