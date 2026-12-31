import sys
path = sys.argv[1]
maxbytes = int(sys.argv[2]) if len(sys.argv) > 2 else 65536
data = open(path, 'rb').read(maxbytes)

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

names = {
    0x1A45DFA3: 'EBML', 0x18538067: 'Segment', 0x114D9B74: 'SeekHead',
    0x1549A966: 'Info', 0x1654AE6B: 'Tracks', 0xAE: 'TrackEntry',
    0xE0: 'Video', 0xE1: 'Audio', 0x1F43B675: 'Cluster',
}
wanted = {
    0xD7: 'TrackNumber', 0x83: 'TrackType', 0x86: 'CodecID',
    0x88: 'FlagDefault', 0x9C: 'FlagLacing', 0x6DE7: 'MinCache',
    0x23E383: 'DefaultDuration', 0xB0: 'PixelWidth', 0xBA: 'PixelHeight',
    0x54B0: 'DisplayWidth', 0x54BA: 'DisplayHeight', 0x9A: 'FlagInterlaced',
    0x53AB: 'StereoMode', 0xB9: 'FlagEnabled', 0xB7: 'FlagForced',
    0x55EE: 'MaxBlockAdditionID', 0x55B0: 'Colour', 0x2EB524: 'ColourSpace',
    0x55B1: 'MatrixCoefficients', 0x55B2: 'BitsPerChannel',
    0x55B9: 'TransferCharacteristics', 0x55BA: 'Primaries',
    0x55BB: 'Range', 0x91: 'ChapterTrackUID', 0x92: 'BlockAdditionID',
    0x41E4: 'BlockAdditionMapping', 0x55B0: 'Colour',
    0x4282: 'DocType',
    0x2AD7B1: 'TimestampScale', 0x4489: 'Duration', 0x4D80: 'MuxingApp', 0x5741: 'WritingApp',
    0x55B0: 'Colour',
}
skip_ids = {0x114D9B74, 0x1549A966, 0x1A45DFA3}

def walk(data, start, end, depth=0):
    i = start
    while i < end - 1:
        try:
            eid, j = read_vint(data, i, keep=True)
        except Exception:
            return
        try:
            sz, k = read_vint(data, j)
        except Exception:
            return
        if sz == (1 << (7 * (k - j))) - 1:
            sz = end - k
        if k + sz > end:
            sz = end - k
        nm = names.get(eid, '')
        if nm in ('EBML', 'Segment', 'Tracks', 'TrackEntry', 'Video', 'Audio', 'Cluster'):
            if nm != 'Cluster':
                print('  ' * depth + f'{nm} size={sz}')
                walk(data, k, k + sz, depth + 1)
            else:
                print('  ' * depth + 'Cluster at', i)
                return
        elif eid in wanted:
            raw = data[k:k + sz]
            if wanted[eid] in ('CodecID', 'DocType', 'MuxingApp', 'WritingApp'):
                val = raw.decode('utf-8', 'replace')
            elif wanted[eid] == 'Duration':
                import struct
                val = struct.unpack('>f' if sz == 4 else '>d', raw)[0] if sz in (4, 8) else int.from_bytes(raw, 'big')
            else:
                val = int.from_bytes(raw, 'big')
            print('  ' * depth + f'{wanted[eid]} = {val}')
        # else skip quietly
        i = k + sz

walk(data, 0, len(data))
