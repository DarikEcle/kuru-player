import sys

path = sys.argv[1]
start = int(sys.argv[2]) if len(sys.argv) > 2 else 1
end = int(sys.argv[3]) if len(sys.argv) > 3 else 10 ** 9
out = []
with open(path, 'r', encoding='utf-8', errors='replace') as f:
    for i, line in enumerate(f, 1):
        if i < start:
            continue
        if i > end:
            break
        out.append(f'{i}: {line}')
sys.stdout.buffer.write(''.join(out).encode('utf-8', errors='replace'))
