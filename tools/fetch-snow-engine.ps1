# 编出长截图的拼接引擎：Snow Shot 的 snow-stitch-images-c（GPL-3.0-or-later）。
#
#   pwsh -File tools\fetch-snow-engine.ps1
#
# 产出 runtime\snow\snow_stitch_images_c.dll（**不进仓库**，.gitignore 有 /runtime/snow/），
# 运行时长截图直接 P/Invoke 它；文件不在时程序自动退回 C# 实现（SnowScrollStitch.Available）。
#
# 源码是 vendor\snow-engine\ 里的那一份（上游 v1.7.1_snow-shot 的 5 个 crate，逐字节原样 +
# 两处构建元数据），所以**上游删库 / 停更都不影响这里能不能编**；只有拉 crates.io 依赖需要网。
# 升级上游用 -Tag/-Upstream（见文末）。
#
# 只编「拼接」这一条链：snow-memory / snow-media / snow-core / snow-stitch-images /
# snow-stitch-images-c。上游 workspace 里其它 crate（OCR、录屏、macOS…）不参与，
# 其中 simd-paddle-ocr-rs 是单独的子模块，直接裁掉就不用拉它。
#
# 需要（都走 PATH）：git、rustup、gcc（mingw-w64，用于 gnu target 链接）。
# 用 gnu target 是因为它不需要 Visual Studio 的 link.exe；产出的 DLL 静态链接
# gcc 运行时，除了 Windows 自带 DLL 没有别的依赖。

[CmdletBinding()]
param(
    # 升级上游时才用到的冻结版本（tag）、仓库地址与工具链。
    [string] $Tag = 'v1.7.1_snow-shot',
    [string] $Repo = 'https://github.com/mg-chao/snow-shot.git',
    [string] $Toolchain = '1.100.1-x86_64-pc-windows-gnu',
    [string] $Target = 'x86_64-pc-windows-gnu',
    # 忽略 vendor\ 里的副本，重新从上游 clone 这个 tag（升级用）。
    [switch] $Upstream
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$vendored = Join-Path $root 'vendor\snow-engine'
$useVendored = (-not $Upstream) -and (Test-Path (Join-Path $vendored 'Cargo.toml'))

$checks = @('rustup', 'gcc')
if (-not $useVendored) { $checks = @('git') + $checks }
foreach ($tool in $checks) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "找不到 $tool：编拼接引擎需要 $($checks -join ' / ') 都在 PATH 上"
    }
}

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('ltools-snow-engine-' + [guid]::NewGuid().ToString('N'))
$checkout = Join-Path $temp 'snow-shot'

try {
    if ($useVendored) {
        # 默认路径：编仓库里那份，不联网、不看上游脸色
        Write-Host "用 vendor\snow-engine\ 里的源码（不用 clone）"
        $manifest = Join-Path $vendored 'Cargo.toml'
    }
    else {
        Write-Host "取 Snow Shot $Tag 的源码…"
        New-Item -ItemType Directory -Path $temp -Force | Out-Null
        & git clone --quiet --depth 1 --branch $Tag $Repo $checkout
        if ($LASTEXITCODE -ne 0) { throw "git clone 失败（$Tag）" }

        $crates = Join-Path $checkout 'snow-crates'
        if (-not (Test-Path (Join-Path $crates 'Cargo.toml'))) { throw "上游布局变了：$crates 里没有 Cargo.toml" }

        # 1) 只留拼接这条链：裁掉 workspace 其它成员，就不需要 OCR 子模块和它的 nightly 工具链。
        $manifest = Join-Path $crates 'Cargo.toml'
        $text = Get-Content $manifest -Raw
        $members = @'
[workspace]
members = [
    "crates/snow-memory",
    "crates/snow-media",
    "crates/snow-core",
    "crates/snow-stitch-images",
    "crates/snow-stitch-images-c",
]
resolver = "3"
'@
        $index = $text.IndexOf('[workspace.package]')
        if ($index -lt 0) { throw "上游布局变了：Cargo.toml 里找不到 [workspace.package]" }
        $text = $members + "`r`n`r`n" + "# simd-paddle-ocr-rs 不在成员里：它要单独的子模块和 nightly 工具链，与拼接无关。`r`n" + $text.Substring($index)
        Set-Content $manifest $text -NoNewline -Encoding utf8

        # 2) 上游的 C API crate 只声明了 staticlib / rlib；C# 要 P/Invoke，得再要一个 cdylib。
        $ffi = Join-Path $crates 'crates\snow-stitch-images-c\Cargo.toml'
        $ffiText = Get-Content $ffi -Raw
        $patched = $ffiText.Replace('crate-type = ["staticlib", "rlib"]', 'crate-type = ["staticlib", "rlib", "cdylib"]')
        if ($patched -eq $ffiText) { throw "上游布局变了：snow-stitch-images-c 的 crate-type 不是预期的那一行" }
        Set-Content $ffi $patched -NoNewline -Encoding utf8
    }

    # 工具链（已经装过就是空操作）。
    Write-Host "准备 Rust 工具链 $Toolchain…"
    & rustup toolchain install $Toolchain --profile minimal
    if ($LASTEXITCODE -ne 0) { throw "rustup toolchain install 失败（$Toolchain）" }

    # 编译。产物放临时目录，别在仓库里留 target\。
    # --locked：编 vendor 那份时用它自己的 Cargo.lock，构建过程不改文件（依赖钉死）。
    # 走 -Upstream 时是新 clone，lock 要先按裁剪后的 members 收敛一次，就不能加 --locked。
    $cargoArgs = @('build', '--release')
    if ($useVendored) { $cargoArgs += '--locked' }
    $cargoArgs += @('--manifest-path', $manifest, '-p', 'snow-stitch-images-c', '--target', $Target)
    Write-Host "编译 snow-stitch-images-c（release，约 1–2 分钟）…"
    $env:CARGO_TARGET_DIR = Join-Path $temp 'target'
    & cargo "+$Toolchain" @cargoArgs
    if ($LASTEXITCODE -ne 0) { throw "cargo build 失败" }

    $built = Join-Path $temp "target\$Target\release\snow_stitch_images_c.dll"
    if (-not (Test-Path $built)) { throw "没找到产物：$built" }

    # 放进 runtime\snow\（csproj 按文件名拷到程序目录）。
    $output = Join-Path $root 'runtime\snow'
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    Copy-Item $built (Join-Path $output 'snow_stitch_images_c.dll') -Force

    $size = [math]::Round((Get-Item (Join-Path $output 'snow_stitch_images_c.dll')).Length / 1MB, 2)
    $from = if ($useVendored) { 'vendor\snow-engine' } else { "上游 $Tag" }
    Write-Host "完成：runtime\snow\snow_stitch_images_c.dll（$size MB，源码 $from）"
}
finally {
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:\CARGO_TARGET_DIR -ErrorAction SilentlyContinue
}

# 升级上游：pwsh -File tools\fetch-snow-engine.ps1 -Tag v新版本 -Upstream
# 编出来之后把新源码覆盖到 vendor\snow-engine\（保留本仓库那两处 Cargo.toml 改动），
# 再同步 vendor\snow-engine\README.md、licenses\SnowShot-NOTICE.txt 与本脚本的默认 -Tag。
