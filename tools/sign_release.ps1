# Re-signs a Unity-built KuruPlayer APK with the private release keystore.
# Unity signs local builds with the debug key; official releases must be
# re-signed with the release key that is kept outside the repository.
#
# Required environment variables:
#   KURU_KEYSTORE        path to the release keystore (PKCS12/JKS)
#   KURU_KEYSTORE_PASS   keystore password
# Optional:
#   KURU_KEY_ALIAS       key alias (default: kuru)
#   KURU_KEY_PASS        key password (default: same as keystore password)
#   APKSIGNER            path to apksigner.bat (default: search PATH)
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\sign_release.ps1 `
#     -Apk app\Builds\Kuru-v0.1.0-beta.1.apk
param(
    [Parameter(Mandatory = $true)][string]$Apk
)

$ErrorActionPreference = 'Stop'
$keystore = $env:KURU_KEYSTORE
$storePass = $env:KURU_KEYSTORE_PASS
$alias = if ($env:KURU_KEY_ALIAS) { $env:KURU_KEY_ALIAS } else { 'kuru' }
$keyPass = if ($env:KURU_KEY_PASS) { $env:KURU_KEY_PASS } else { $storePass }

if (-not $keystore -or -not (Test-Path $keystore)) { throw 'Set KURU_KEYSTORE to the release keystore path.' }
if (-not $storePass) { throw 'Set KURU_KEYSTORE_PASS.' }
if (-not (Test-Path $Apk)) { throw "APK not found: $Apk" }

$apksigner = $env:APKSIGNER
if (-not $apksigner) {
    $cmd = Get-Command apksigner.bat -ErrorAction SilentlyContinue
    if ($cmd) { $apksigner = $cmd.Source }
}
if (-not $apksigner) { throw 'apksigner.bat not found. Add Android build-tools to PATH or set APKSIGNER.' }

$tmp = "$Apk.signed.tmp"
Remove-Item $tmp -ErrorAction SilentlyContinue
& $apksigner sign --ks $keystore --ks-key-alias $alias `
    --ks-pass "pass:$storePass" --key-pass "pass:$keyPass" `
    --v1-signing-enabled false --v2-signing-enabled true --v3-signing-enabled true `
    --v4-signing-enabled false --out $tmp $Apk
if ($LASTEXITCODE -ne 0) { throw "apksigner sign failed ($LASTEXITCODE)" }

& $apksigner verify --print-certs $tmp
if ($LASTEXITCODE -ne 0) { throw "apksigner verify failed ($LASTEXITCODE)" }

Move-Item $tmp $Apk -Force
Write-Host "Signed $Apk"
