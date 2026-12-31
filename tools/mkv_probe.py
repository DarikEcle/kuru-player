import os
import sys

p = sys.argv[1] if len(sys.argv) > 1 else os.environ.get('KURU_MVC_SAMPLE', 'sample-mvc.mkv')
f = open(p, 'rb')
data = f.read(4 * 1024 * 1024)


def vint(data, i, keep=False):
    b = data[i]
    l = 0
    m = 0x80
    while l < 8 and not (b & m):
        l += 1
        m >>= 1
    if l >= 8:
        raise ValueError('bad vint')
    val = b if keep else b & (m - 1)
    for k in range(1, l + 1):
        val = (val << 8) | data[i + k]
    return val, i + l + 1


names = {
    0x1A45DFA3: 'EBML', 0x18538067: 'Segment', 0x114D9B74: 'SeekHead',
    0x1549A966: 'Info', 0x2AD7B1: 'TimestampScale', 0x4489: 'Duration',
    0x1654AE6B: 'Tracks', 0xAE: 'TrackEntry', 0xD7: 'TrackNumber',
    0x83: 'TrackType', 0x86: 'CodecID', 0x63A2: 'CodecPrivate',
    0x23E383: 'DefaultDuration', 0x53AB: 'StereoMode', 0xB0: 'PixelWidth',
    0xBA: 'PixelHeight', 0xE0: 'Video', 0x1F43B675: 'Cluster',
    0x56AA: 'CodecDelay', 0x56BB: 'SeekPreRoll', 0xA3: 'SimpleBlock',
    0xA0: 'BlockGroup', 0xA1: 'Block', 0xEC: 'Void', 0x1254C367: 'Tags',
    0x45A3: 'Name', 0x4282: 'DocType', 0x4287: 'DocTypeVersion',
}


def elements(data, start, end, depth=0, maxdepth=5):
    i = start
    while i < end - 2:
        try:
            eid, j = vint(data, i, keep=True)
            sz, k = vint(data, j)
        except Exception:
            return
        if sz == (1 << (7 * (k - j))) - 1:
            sz = end - k
        if k + sz > end:
            sz = end - k
        nm = names.get(eid, hex(eid))
        if depth <= maxdepth and nm != 'Cluster':
            print('  ' * depth + f'{nm} id={hex(eid)} size={sz} at {i}')
        if nm in ('EBML', 'Segment', 'SeekHead', 'Info', 'Tracks', 'TrackEntry', 'Video'):
            elements(data, k, k + sz, depth + 1, maxdepth)
        elif nm in ('DefaultDuration', 'StereoMode', 'TimestampScale', 'Duration'):
            print('  ' * depth, nm, '=', int.from_bytes(data[k:k + sz], 'big'))
        elif nm == 'CodecID':
            print('  ' * depth, 'CodecID=', data[k:k + sz])
        elif nm == 'CodecPrivate':
            cp = data[k:k + sz]
            print('  ' * depth, 'CodecPrivate len=', len(cp), cp[:60].hex())
        elif nm == 'Cluster':
            return
        if nm == 'Tracks' and depth > 0:
            # print first cluster position passed
            pass
        i = k + sz


elements(data, 0, len(data), 0, 4)
