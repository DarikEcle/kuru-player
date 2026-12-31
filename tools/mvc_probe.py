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
# find all occurrences of 'mvcC' and of NAL start codes
j = cp.find(b'mvcC')
print('mvcC at', j)
for k in range(j - 8, j + 60):
    print(k, hex(cp[k]), chr(cp[k]) if 32 <= cp[k] < 127 else '.')
