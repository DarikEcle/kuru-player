import os
import sys

path = sys.argv[1] if len(sys.argv) > 1 else os.environ.get('KURU_MVC_SAMPLE', 'sample-mvc.mkv')
data = open(path, 'rb').read(80)
print(' '.join(f'{b:02x}' for b in data))
