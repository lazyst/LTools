# 编出长截图的拼接引擎：Snow Shot 的 snow-stitch-images-c（GPL-3.0-or-later）。
#
#   pwsh -File tools\fetch-snow-engine.ps1
#
# 产出 runtime\snow\snow_stitch_images_c.dll（**不进仓库**，.gitignore 有 /runtime/snow/），
# 运行时长截图直接 P/Invoke 它；文件不在时程序自动退回 C# 实现（SnowScrollStitch.Available）。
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
    # 上游冻结版本（tag）。换版本时同步 licenses\SnowShot-NOTICE.txt 里的 commit。
    [string] $Tag = 'v1.7.1_snow-shot',
    [string] $Repo = 'https://github.com/mg-chao/snow-shot.git',
    # 编译用的 Rust 工具链（上游 crate 要求 rust-version >= 1.97.1）。
    [string] $Toolchain = '1.100.1-x86_64-pc-windows-gnu',
    [string] $Target = 'x86_64-pc-windows-gnu'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$checks = @('git', 'rustup', 'gcc')
foreach ($tool in $checks) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "找不到 $tool：编拼接引擎需要 $($checks -join ' / ') 都在 PATH 上"
    }
}

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('ltools-snow-engine-' + [guid]::NewGuid().ToString('N'))
$checkout = Join-Path $temp 'snow-shot'

try {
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
    $text = $members + "`r`n`r`n" + $text.Substring($index)

    # 上游那几行 `# Keep the independent OCR submodule …` 注释随 members 一起被换掉了，
    # 这里把同一个意思补回去（workspace 已经不含它，留着免得下次有人以为漏了）。
    $text = $text.Replace('[workspace.package]', "# simd-paddle-ocr-rs 不在成员里：它要单独的子模块和 nightly 工具链，与拼接无关。`r`n[workspace.package]")
    Set-Content $manifest $text -NoNewline -Encoding utf8

    # 2) 上游的 C API crate 只声明了 staticlib / rlib；C# 要 P/Invoke，得再要一个 cdylib。
    $ffi = Join-Path $crates 'crates\snow-stitch-images-c\Cargo.toml'
    $ffiText = Get-Content $ffi -Raw
    $patched = $ffiText.Replace('crate-type = ["staticlib", "rlib"]', 'crate-type = ["staticlib", "rlib", "cdylib"]')
    if ($patched -eq $ffiText) { throw "上游布局变了：snow-stitch-images-c 的 crate-type 不是预期的那一行" }
    Set-Content $ffi $patched -NoNewline -Encoding utf8

    # 3) 工具链（已经装过就是空操作）。
    Write-Host "准备 Rust 工具链 $Toolchain…"
    & rustup toolchain install $Toolchain --profile minimal
    if ($LASTEXITCODE -ne 0) { throw "rustup toolchain install 失败（$Toolchain）" }

    # 4) 编译。
    Write-Host "编译 snow-stitch-images-c（release，约 1–2 分钟）…"
    $env:CARGO_TARGET_DIR = Join-Path $temp 'target'
    & cargo "+$Toolchain" build --release --manifest-path $manifest -p snow-stitch-images-c --target $Target
    if ($LASTEXITCODE -ne 0) { throw "cargo build 失败" }

    $built = Join-Path $temp "target\$Target\release\snow_stitch_images_c.dll"
    if (-not (Test-Path $built)) { throw "没找到产物：$built" }

    # 5) 放进 runtime\snow\（csproj 按文件名拷到程序目录）。
    $output = Join-Path $root 'runtime\snow'
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    Copy-Item $built (Join-Path $output 'snow_stitch_images_c.dll') -Force

    $size = [math]::Round((Get-Item (Join-Path $output 'snow_stitch_images_c.dll')).Length / 1MB, 2)
    Write-Host "完成：runtime\snow\snow_stitch_images_c.dll（$size MB，Snow Shot $Tag）"
}
finally {
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:\CARGO_TARGET_DIR -ErrorAction SilentlyContinue
}
