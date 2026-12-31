data = open(r'D:\randmproj\opencode\video\3D-full-MVC.mkv', 'rb').read(0x4000)
i = data.find(b'\x63\xa2')
b = data[i + 2]
l = 0
m = 0x80
while not (b & m):
    l += 1
    m >>= 1
sz = b & (m - 1)
for k in range(1, l + 1):
    sz = (sz << 8) | data[i + 2 + k]
cp = data[i + 3 + l:i + 3 + l + sz]
for off in range(0, len(cp), 16):
    chunk = cp[off:off + 16]
    print(f'{off:04x}: ' + ' '.join(f'{x:02x}' for x in chunk) + '  ' + ''.join(chr(x) if 32 <= x < 127 else '.' for x in chunk))
