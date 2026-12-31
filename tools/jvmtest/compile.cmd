@echo off
setlocal
set ROOT=%~dp0..\..
set LIB=%ROOT%\app\Library\Bee\Android\Prj\IL2CPP\Gradle\unityLibrary\libs\media3-classes
if not defined GRADLE_USER_HOME set GRADLE_USER_HOME=%USERPROFILE%\.gradle
set GUAVA=%GRADLE_USER_HOME%\caches\modules-2\files-2.1\com.google.guava\guava\33.3.1-android\36162b3b4e9df67dae90db62a2c54616ca42c1bd\guava-33.3.1-android.jar
set FA=%GRADLE_USER_HOME%\caches\modules-2\files-2.1\com.google.guava\failureaccess\1.0.2\c4a06a64e650562f30b7bf9aaec1bfed43aca12b\failureaccess-1.0.2.jar
set ANDJAR=C:\Program Files\Unity\Hub\Editor\6000.6.6f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platforms\android-36\android.jar
set CP=%LIB%\media3-common-1.7.1-classes.jar;%LIB%\media3-extractor-1.7.1-classes.jar;%LIB%\media3-decoder-1.7.1-classes.jar;%LIB%\media3-datasource-1.7.1-classes.jar;%LIB%\media3-exoplayer-1.7.1-classes.jar;%LIB%\media3-container-1.7.1-classes.jar;%GUAVA%;%FA%;%ANDJAR%
set OUT=%~dp0out
if not exist "%OUT%" mkdir "%OUT%"
javac -nowarn -cp "%CP%" -d "%OUT%" "%~dp0stubs\android\util\Log.java" "%~dp0stubs\android\util\SparseArray.java" "%~dp0stubs\android\text\TextUtils.java" "%~dp0ExtractorHarness.java" "%ROOT%\app\Assets\Plugins\Android\AmbientMatroskaExtractor.java"
if errorlevel 1 exit /b 1
echo COMPILED
