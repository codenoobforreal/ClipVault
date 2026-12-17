#Requires -Version 5.1
<#
  ClipVault 第三方运行时一键获取（FFmpeg / libmpv）
  - 固定 URL + SHA256 校验（哈希来自 .artifacts/verify-clipvault/size-baseline/vendor-verification.json）
  - GitHub 直连慢时按 gh-proxy 镜像顺序回退（gh-proxy.org -> gh-proxy.com -> ghfast.top -> 直连）
  - FFmpeg 成套安装：先删除 runtime/ffmpeg/ 旧 exe 与 av*/sw*/postproc DLL，再整套复制，
    绝不逐文件混装（见 AGENTS.md 防复发规则 8，scripts/check-repeated-mistakes.py 规则 8 校验）
  - 下载缓存于 .artifacts/runtime-downloads/（已 gitignore），命中哈希则不重复下载

  用法（仓库根目录）：
    powershell -ExecutionPolicy Bypass -File scripts/fetch-runtime.ps1                 # 安装 ffmpeg + libmpv
    powershell -ExecutionPolicy Bypass -File scripts/fetch-runtime.ps1 -Component ffmpeg
    powershell -ExecutionPolicy Bypass -File scripts/fetch-runtime.ps1 -Force           # 忽略缓存重新下载
#>
param(
  [ValidateSet('all', 'ffmpeg', 'libmpv')]
  [string]$Component = 'all',
  [string]$DestRoot = '',
  [string]$CacheDir = '',
  [switch]$Force
)

$ErrorActionPreference = 'Stop'
$Repo = Split-Path -Parent $PSScriptRoot
if (-not $DestRoot) { $DestRoot = Join-Path $Repo 'runtime' }
if (-not $CacheDir) { $CacheDir = Join-Path $Repo '.artifacts\runtime-downloads' }

# 固定版本（升级时同步更新 URL 与 SHA256，并跑 scripts/check-repeated-mistakes.py 规则 8）
$Assets = @(
  @{
    Name   = 'ffmpeg'
    File   = 'ffmpeg-7.1-full_build-shared.7z'
    Url    = 'https://github.com/GyanD/codexffmpeg/releases/download/7.1/ffmpeg-7.1-full_build-shared.7z'
    Sha256 = '01915dfe8591248be20d3d83453c91c1f71cfd10c07460e6fa2d2e667f513606'
  },
  @{
    Name   = 'libmpv'
    File   = 'mpv-dev-lgpl-x86_64-20261215-git-9880c3f7a5.7z'
    Url    = 'https://github.com/zhongfly/mpv-winbuild/releases/download/2026-12-15-9880c3f7a5/mpv-dev-lgpl-x86_64-20261215-git-9880c3f7a5.7z'
    Sha256 = 'a5036bf918ccc1f2d0c02d249ab7303ae8c79c0d5a2e36b16f2e1c87f7a50479'
  }
)
# gh-proxy 镜像优先（实测 gh-proxy.org 约 185-255 KB/s；ghfast.top 后期对 GyanD 返回 302/空，靠哈希兜底）
$Mirrors = @('https://gh-proxy.org/', 'https://gh-proxy.com/', 'https://ghfast.top/')

function Get-Sha256([string]$Path) {
  return (Get-FileHash -Algorithm SHA256 -Path $Path).Hash.ToLowerInvariant()
}

function Get-SevenZip {
  foreach ($c in @(
      (Join-Path $env:ProgramFiles '7-Zip\7z.exe'),
      (Join-Path ${env:ProgramFiles(x86)} '7-Zip\7z.exe')
    )) {
    if ($c -and (Test-Path $c)) { return $c }
  }
  $cmd = Get-Command 7z.exe -ErrorAction SilentlyContinue
  if ($cmd) { return $cmd.Source }
  if (Get-Command tar.exe -ErrorAction SilentlyContinue) { return 'tar' }  # bsdtar 可解 7z
  throw '找不到 7z.exe 或 tar.exe，无法解压运行时归档'
}

function Expand-SevenZip([string]$SevenZip, [string]$Archive, [string]$OutDir, [string[]]$Entries = @()) {
  New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
  if ($SevenZip -eq 'tar') {
    if ($Entries.Count -gt 0) {
      & tar -xf $Archive -C $OutDir @Entries
    } else {
      & tar -xf $Archive -C $OutDir
    }
  } elseif ($Entries.Count -gt 0) {
    & $SevenZip x $Archive "-o$OutDir" -y @Entries | Out-Null
  } else {
    & $SevenZip x $Archive "-o$OutDir" -y | Out-Null
  }
  if ($LASTEXITCODE -ne 0) { throw "解压失败（exit=$LASTEXITCODE）：$Archive" }
}

function Get-AssetFile([hashtable]$Asset) {
  New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null
  $dest = Join-Path $CacheDir $Asset.File
  if (-not $Force -and (Test-Path $dest)) {
    $h = Get-Sha256 $dest
    if ($h -eq $Asset.Sha256) {
      Write-Host "[fetch] $($Asset.Name): 命中缓存 $dest"
      return $dest
    }
    Write-Host "[fetch] $($Asset.Name): 缓存哈希不匹配（$h），重新下载"
    Remove-Item $dest -Force
  }
  $urls = @()
  foreach ($m in $Mirrors) { $urls += ($m + $Asset.Url) }
  $urls += $Asset.Url  # 直连兜底
  $tmp = "$dest.part"
  foreach ($u in $urls) {
    Write-Host "[fetch] $($Asset.Name): 下载 $u"
    try {
      & curl.exe -L --fail --connect-timeout 20 --max-time 900 --retry 2 --retry-delay 3 -o $tmp $u
      if ($LASTEXITCODE -ne 0) { throw "curl exit $LASTEXITCODE" }
      $h = Get-Sha256 $tmp
      if ($h -ne $Asset.Sha256) { throw "SHA256 不匹配：$h（期望 $($Asset.Sha256)）" }
      Move-Item -Force $tmp $dest
      Write-Host "[fetch] $($Asset.Name): 校验通过 $dest"
      return $dest
    } catch {
      Write-Host "[fetch] $($Asset.Name): 失败 — $($_.Exception.Message)"
      Remove-Item $tmp -Force -ErrorAction SilentlyContinue
    }
  }
  throw "$($Asset.Name): 所有镜像与直连均失败"
}

function Install-Ffmpeg([hashtable]$Asset) {
  $archive = Get-AssetFile $Asset
  $sevenZip = Get-SevenZip
  $extract = Join-Path $env:TEMP "clipvault-fetch-ffmpeg"
  Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
  Expand-SevenZip $sevenZip $archive $extract
  $ffmpegExe = Get-ChildItem $extract -Recurse -Filter 'ffmpeg.exe' | Select-Object -First 1
  if (-not $ffmpegExe) { throw '归档中找不到 ffmpeg.exe' }
  $binDir = $ffmpegExe.Directory.FullName

  $dest = Join-Path $DestRoot 'ffmpeg'
  New-Item -ItemType Directory -Force -Path $dest | Out-Null
  # 成套替换：旧 exe 与全部 av*/sw*/postproc DLL 一并删除，杜绝新旧系列混用
  foreach ($p in @('ffmpeg.exe', 'ffprobe.exe', 'av*.dll', 'sw*.dll', 'postproc*.dll')) {
    Get-ChildItem $dest -Filter $p -File -ErrorAction SilentlyContinue | Remove-Item -Force
  }
  Copy-Item (Join-Path $binDir 'ffmpeg.exe') $dest
  Copy-Item (Join-Path $binDir 'ffprobe.exe') $dest
  $families = @('avcodec-*.dll', 'avdevice-*.dll', 'avfilter-*.dll', 'avformat-*.dll',
    'avutil-*.dll', 'postproc-*.dll', 'swresample-*.dll', 'swscale-*.dll')
  $dllCount = 0
  foreach ($f in $families) {
    $dlls = Get-ChildItem $binDir -Filter $f -File
    if (-not $dlls) { throw "归档缺少成套 DLL：$f" }
    foreach ($d in $dlls) { Copy-Item $d.FullName $dest; $dllCount++ }
  }
  # 运行验证：exe 能启动即证明导入表所需 DLL 全部就位
  $ver = & (Join-Path $dest 'ffmpeg.exe') -version 2>$null | Select-Object -First 1
  if ($LASTEXITCODE -ne 0 -or -not $ver) { throw 'ffmpeg.exe -version 运行失败（DLL 缺失或损坏）' }
  $probe = & (Join-Path $dest 'ffprobe.exe') -version 2>$null | Select-Object -First 1
  if ($LASTEXITCODE -ne 0 -or -not $probe) { throw 'ffprobe.exe -version 运行失败（DLL 缺失或损坏）' }
  Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
  Write-Host "[fetch] ffmpeg: 已成套安装到 $dest（$dllCount 个 DLL）"
  Write-Host "[fetch] ffmpeg: $ver"
}

function Install-Libmpv([hashtable]$Asset) {
  $archive = Get-AssetFile $Asset
  $sevenZip = Get-SevenZip
  $extract = Join-Path $env:TEMP 'clipvault-fetch-libmpv'
  Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
  Expand-SevenZip $sevenZip $archive $extract @('libmpv-2.dll')
  $dll = Join-Path $extract 'libmpv-2.dll'
  if (-not (Test-Path $dll)) { throw '归档中找不到 libmpv-2.dll' }
  $dest = Join-Path $DestRoot 'libmpv\win-x64'
  New-Item -ItemType Directory -Force -Path $dest | Out-Null
  Copy-Item $dll (Join-Path $dest 'libmpv-2.dll') -Force
  $size = (Get-Item (Join-Path $dest 'libmpv-2.dll')).Length
  $sha = Get-Sha256 (Join-Path $dest 'libmpv-2.dll')
  Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
  Write-Host "[fetch] libmpv: 已安装到 $dest（$size 字节，SHA256=$sha）"
}

$assets = switch ($Component) {
  'ffmpeg' { @($Assets | Where-Object { $_.Name -eq 'ffmpeg' }) }
  'libmpv' { @($Assets | Where-Object { $_.Name -eq 'libmpv' }) }
  default  { $Assets }
}
foreach ($a in $assets) {
  if ($a.Name -eq 'ffmpeg') { Install-Ffmpeg $a } else { Install-Libmpv $a }
}
Write-Host "[fetch] 完成（DestRoot=$DestRoot）。建议随后运行："
Write-Host "  python scripts/check-repeated-mistakes.py          # 规则 8 校验 ffmpeg 成套性"
Write-Host "  python .agents/skills/verify-clipvault/scripts/control_clipvault.py doctor"
