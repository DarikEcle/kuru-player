import zipfile
z=zipfile.ZipFile(r'..\..\app\Builds\KuruPlayer.apk')
d=z.read('classes.dex')
txt=d.decode('latin-1','replace')
for name in ['AmbientMatroskaExtractor','FrameRateTrackOutput','filterM','MatroskaExtractor']:
    print(repr(name), txt.count(name))
print('total_bytes', len(d))