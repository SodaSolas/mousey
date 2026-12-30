# 编出两个发布用 exe 和一个安装包并签名。证书按主题从当前用户的证书库里找，私钥不出证书库。
$ErrorActionPreference = 'Stop'
$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.Subject -eq 'CN=Saisaki' -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } | Sort-Object NotAfter -Descending | Select-Object -First 1
if (-not $cert) { throw '证书库里没有 CN=Saisaki 的代码签名证书' }
$signtool = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $signtool) { throw '没装 Windows SDK，找不到 signtool' }
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw '没装 Inno Setup 6，打不了安装包：winget install JRSoftware.InnoSetup' }

$out = Join-Path $PSScriptRoot 'publish'
$variants = @(
    @{ Name = 'Mousey-win-x64-net10.exe'; Args = @('--self-contained', 'false') }
    @{ Name = 'Mousey-win-x64.exe'; Args = @('--self-contained', 'true', '-p:EnableCompressionInSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true') }
)
New-Item -ItemType Directory -Force $out | Out-Null
foreach ($v in $variants) {
    $stage = Join-Path $PSScriptRoot "obj\stage-$($v.Name)"
    dotnet publish $PSScriptRoot -c Release -o $stage -v q -nologo "-p:ReleaseAsset=$($v.Name)" @($v.Args)
    if ($LASTEXITCODE) { throw "编译失败：$($v.Name)" }
    $exe = Join-Path $out $v.Name
    Copy-Item (Join-Path $stage 'Mousey.exe') $exe -Force
    & $signtool.FullName sign /q /sha1 $cert.Thumbprint /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $exe
    if ($LASTEXITCODE) { throw "签名失败：$($v.Name)" }
    "{0}  {1:N0} 字节  {2}" -f $v.Name, (Get-Item $exe).Length, (Get-FileHash $exe -Algorithm SHA256).Hash
}

# 安装包里装的是自带运行时那个；$q、$f 是 Inno Setup 的写法，卸载程序也会一起签
$full = Join-Path $out 'Mousey-win-x64.exe'
$sign = '$q' + $signtool.FullName + '$q sign /q /sha1 ' + $cert.Thumbprint + ' /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $f'
& $iscc /Q "/DVersion=$((Get-Item $full).VersionInfo.ProductVersion)" "/DSource=$full" "/DOut=$out" /DSign "/Ssaisaki=$sign" (Join-Path $PSScriptRoot 'setup.iss')
if ($LASTEXITCODE) { throw '打安装包失败' }
$exe = Join-Path $out 'Mousey-Setup.exe'
"{0}  {1:N0} 字节  {2}" -f 'Mousey-Setup.exe', (Get-Item $exe).Length, (Get-FileHash $exe -Algorithm SHA256).Hash
