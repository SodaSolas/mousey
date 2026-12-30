# 编出两个发布用 exe 并签名。证书按主题从当前用户的证书库里找，私钥不出证书库。
$ErrorActionPreference = 'Stop'
$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.Subject -eq 'CN=Saisaki' -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } | Sort-Object NotAfter -Descending | Select-Object -First 1
if (-not $cert) { throw '证书库里没有 CN=Saisaki 的代码签名证书' }
$signtool = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $signtool) { throw '没装 Windows SDK，找不到 signtool' }

$out = Join-Path $PSScriptRoot 'publish'
$variants = @(
    @{ Name = 'TaskbarBattery-win-x64-net10.exe'; Args = @('--self-contained', 'false') }
    @{ Name = 'TaskbarBattery-win-x64.exe'; Args = @('--self-contained', 'true', '-p:EnableCompressionInSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true') }
)
New-Item -ItemType Directory -Force $out | Out-Null
foreach ($v in $variants) {
    $stage = Join-Path $PSScriptRoot "obj\stage-$($v.Name)"
    dotnet publish $PSScriptRoot -c Release -o $stage -v q -nologo "-p:ReleaseAsset=$($v.Name)" @($v.Args)
    if ($LASTEXITCODE) { throw "编译失败：$($v.Name)" }
    $exe = Join-Path $out $v.Name
    Copy-Item (Join-Path $stage 'TaskbarBattery.exe') $exe -Force
    & $signtool.FullName sign /q /sha1 $cert.Thumbprint /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $exe
    if ($LASTEXITCODE) { throw "签名失败：$($v.Name)" }
    "{0}  {1:N0} 字节  {2}" -f $v.Name, (Get-Item $exe).Length, (Get-FileHash $exe -Algorithm SHA256).Hash
}
