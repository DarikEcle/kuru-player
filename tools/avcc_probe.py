import os
import sys

path = sys.argv[1] if len(sys.argv) > 1 else os.environ.get('KURU_MVC_SAMPLE', 'sample-mvc.mkv')
data = open(path, 'rb').read(0x4000)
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
print('cp len', len(cp))
pos = 0
print('version', cp[0], 'profile', cp[1], 'compat', hex(cp[2]), 'level', cp[3], 'nalLenSize', hex(cp[4]))
pos = 5
n = cp[pos] & 0x1f
pos += 1
print('nsps', n)
for _ in range(n):
    ln = int.from_bytes(cp[pos:pos + 2], 'big')
    pos += 2
    print('  sps len', ln, 'hdr', hex(cp[pos]), 'profile', cp[pos + 1])
    pos += ln
n = cp[pos]
pos += 1
print('npps', n)
for _ in range(n):
    ln = int.from_bytes(cp[pos:pos + 2], 'big')
    pos += 2
    print('  pps len', ln, 'first', cp[pos:pos + 8].hex())
    pos += ln
if cp[4] & 0x40:
    print('chroma fmt', cp[pos])
    pos += 1
# remaining
print('remaining', len(cp) - pos, cp[pos:pos + 120].hex())
# print remaining bytes structure guess
rem = cp[pos:]
print(rem[:64].hex(' '))
