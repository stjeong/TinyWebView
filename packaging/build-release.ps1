# Builds the release files into $OutDir:
#   TinyWebView-<ver>-win-x64.zip  <tfm>\TinyWebView.exe (single file) and <tfm>\TinyWebViewHost.dll for
#                                  net8.0-windows to net11.0-windows, README.md, LICENSE
#   TinyWebView-<ver>-x64.msix     signed MSIX package of the viewer (the net8.0-windows one)
#   TinyWebView-<ver>.cer          the public certificate, when the package was signed with a self-signed one
#   TinyWebView.<ver>.nupkg        NuGet package: TinyWebViewHost.dll and TinyWebView.exe, net8.0 to net11.0
#
# Signing: if MSIX_CERTIFICATE (base64 of a .pfx) and MSIX_CERTIFICATE_PASSWORD are set, that certificate
# is used. Otherwise a self-signed certificate (CN=TinyWebView) is made for this run and removed again.
#
# Usage: pwsh packaging\build-release.ps1 [-OutDir artifacts]
param([string]$OutDir = "artifacts")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

function Invoke-Tool([string]$exe) {
    & $exe @args
    if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($exe)) failed with exit code $LASTEXITCODE" }
}

# ---- version from the csproj ----
$version = ([xml](Get-Content src\TinyWebView.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in src\TinyWebView.csproj" }
$msixVersion = (($version -split '\.') + @('0', '0', '0'))[0..2] -join '.'
$msixVersion += '.0'
Write-Host "Version $version (MSIX $msixVersion)"
if ($env:GITHUB_OUTPUT) { "version=$version" | Out-File $env:GITHUB_OUTPUT -Append -Encoding utf8 }

$work = Join-Path $root "obj-release"
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $work, $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

# ---- build ----
function Get-Tfms([string]$csproj) {
    (([xml](Get-Content $csproj)).Project.PropertyGroup.TargetFrameworks | Where-Object { $_ } | Select-Object -First 1).Trim() -split ';'
}
$tfms = Get-Tfms src\TinyWebView.csproj
if (((Get-Tfms src\Client\TinyWebViewHost.csproj) -join ';') -ne ($tfms -join ';')) {
    throw "src\TinyWebView.csproj and src\Client\TinyWebViewHost.csproj must have the same TargetFrameworks"
}
foreach ($tfm in $tfms) {
    Invoke-Tool dotnet publish src\TinyWebView.csproj -c Release -f $tfm -o "$work\app\$tfm"
    Invoke-Tool dotnet publish src\Client\TinyWebViewHost.csproj -c Release -f $tfm -o "$work\host\$tfm"
}

# ---- zip ----
$zipDir = "$work\zip"
New-Item -ItemType Directory -Force $zipDir | Out-Null
Copy-Item README.md, LICENSE $zipDir
foreach ($tfm in $tfms) {
    New-Item -ItemType Directory -Force "$zipDir\$tfm" | Out-Null
    Copy-Item "$work\app\$tfm\TinyWebView.exe", "$work\host\$tfm\TinyWebViewHost.dll" "$zipDir\$tfm"
}
$zip = Join-Path $OutDir "TinyWebView-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path "$zipDir\*" -DestinationPath $zip
Write-Host "Created $zip"

# ---- NuGet package (host DLL + viewer exe) ----
Invoke-Tool dotnet pack src\Client\TinyWebViewHost.csproj -c Release -o $OutDir "-p:ViewerDir=$work\app" "-p:PackageVersion=$version"
Write-Host "Created $(Join-Path $OutDir "TinyWebView.$version.nupkg")"

# ---- signing certificate ----
$pfx = "$work\sign.pfx"
$password = $env:MSIX_CERTIFICATE_PASSWORD
$selfSigned = $null
if ($env:MSIX_CERTIFICATE) {
    [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:MSIX_CERTIFICATE))
    $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $pfx, $password
    $publisher = $cert.Subject
} else {
    $password = [Guid]::NewGuid().ToString('N')
    $selfSigned = New-SelfSignedCertificate -Type Custom -Subject "CN=TinyWebView" -KeyUsage DigitalSignature `
        -FriendlyName "TinyWebView MSIX (temporary)" -CertStoreLocation Cert:\CurrentUser\My `
        -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}") -NotAfter (Get-Date).AddYears(3)
    Export-PfxCertificate -Cert $selfSigned -FilePath $pfx -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
    Export-Certificate -Cert $selfSigned -FilePath (Join-Path $OutDir "TinyWebView-$version.cer") | Out-Null
    $publisher = $selfSigned.Subject
}

try {
    # ---- MSIX ----
    $sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\makeappx.exe" |
        Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
    if (-not $sdk) { throw "Windows SDK (makeappx.exe) not found" }
    $makeappx = $sdk.FullName
    $signtool = Join-Path $sdk.DirectoryName "signtool.exe"

    $pkg = "$work\msix"
    New-Item -ItemType Directory -Force $pkg | Out-Null
    Copy-Item "$work\app\$($tfms[0])\TinyWebView.exe" $pkg   # the oldest target: runs on any later runtime
    Copy-Item packaging\Assets $pkg -Recurse
    $manifest = (Get-Content packaging\AppxManifest.xml -Raw -Encoding utf8).Replace('$VERSION$', $msixVersion).Replace('$PUBLISHER$', [Security.SecurityElement]::Escape($publisher))
    [IO.File]::WriteAllText("$pkg\AppxManifest.xml", $manifest, (New-Object Text.UTF8Encoding $false))

    $msix = Join-Path $OutDir "TinyWebView-$version-x64.msix"
    Invoke-Tool $makeappx pack /o /d $pkg /p $msix
    Invoke-Tool $signtool sign /fd SHA256 /f $pfx /p $password $msix
    Write-Host "Created $msix (publisher $publisher)"
}
finally {
    if ($selfSigned) { Remove-Item "Cert:\CurrentUser\My\$($selfSigned.Thumbprint)" -Force }
    Remove-Item $pfx -Force -ErrorAction SilentlyContinue
}
