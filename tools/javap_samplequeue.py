import subprocess
jar = r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-exoplayer-1.7.1-classes.jar'
common = r'app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes\media3-common-1.7.1-classes.jar'
r = subprocess.run(['javap', '-classpath', jar + ';' + common, '-p', 'androidx.media3.exoplayer.SampleQueue'], capture_output=True, text=True)
print(r.stdout)
