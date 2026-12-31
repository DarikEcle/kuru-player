import subprocess, sys
cp = sys.argv[1]
cls = sys.argv[2]
extra = sys.argv[3:]
r = subprocess.run(['javap', '-classpath', cp] + extra + [cls], capture_output=True, text=True)
print(r.stdout)
print('STDERR:', r.stderr)
