data = open(r'D:\randmproj\opencode\video\3D-full-MVC.mkv', 'rb').read(80)
print(' '.join(f'{b:02x}' for b in data))
