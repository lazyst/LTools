# 下载 / 更新随包分发的 ffmpeg（录屏编码用）。
#
#   pwsh -File tools\fetch-ffmpeg.ps1
#
# 两个来源，GitHub 优先：
#   1. GitHub 镜像 GyanD/codexffmpeg 的 latest release 里挑 *-essentials_build.zip，
#      走 browser_download_url 下载。同一批 gyan.dev essentials 构建的再发布，包内同样是
#      bin\ffmpeg.exe，且 GitHub 比 gyan.dev 本站稳（2026-12 那轮 gyan.dev 整站 503
#      一天多，害得 v2.6.56 的 Release 一直是空的）。
#   2. 上面拿不到（API 失败、没有 asset、下载失败）才退回 gyan.dev 原始地址兜底。
# 两边都失败就报错让 job 失败，别悄悄打包一个没有 ffmpeg 的版本。
#
# 只取「essentials」构建里的 ffmpeg.exe（单文件、静态链接，约 100 MB）；
# ffprobe / ffplay 与 LTools 无关，不进发布包。二进制**不进仓库**（.gitignore 有
# /runtime/ffmpeg/），只在本地构建 / CI 发布前临时放进去。
#
# GPL 要求随二进制提供许可证与源码出处，故同步写 licenses\FFmpeg-NOTICE.txt。
#
# 已存在即跳过，-Force 重新下载：二进制不进仓库，本地反复构建 / 发布不该每次都重下 100 MB。
# 「已存在」= runtime\ffmpeg\ffmpeg.exe 是非空文件、能跑 -version，且 licenses\FFmpeg-NOTICE.txt
# 也在（NOTICE 与现有 exe 对应；缺了就属于需要补齐，走下载）。

[CmdletBinding()]
param(
    # 固定版本 / 排查时传具体 zip 地址：给了就只下这一个，不再自动找来源。
    [string] $Url,
    # 无视本地已有的 ffmpeg，强制重新下载并覆盖（含重写 NOTICE）。
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $root 'runtime\ffmpeg'
$licenses = Join-Path $root 'licenses'
$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('ltools-ffmpeg-' + [guid]::NewGuid().ToString('N'))
$zip = Join-Path $temp 'ffmpeg.zip'
$extract = Join-Path $temp 'extract'

# gyan.dev 本站：兜底用，地址不带版本号，永远指最新 essentials release。
$gyanUrl = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
$apiUrl = 'https://api.github.com/repos/GyanD/codexffmpeg/releases/latest'

# GitHub 镜像的 essentials zip 直链；查不到 / 查失败返回 $null，由调用方走兜底。
# 查 API 重试三次：网络偶尔 TLS 握手失败，不该因此就掉到（可能正在 503 的）gyan.dev。
function Get-GitHubMirrorUrlFromApi {
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            $release = Invoke-RestMethod -Uri $apiUrl -TimeoutSec 60 -Headers @{
                'User-Agent' = 'ltools-fetch-ffmpeg'      # GitHub API 拒绝没有 UA 的请求
                'Accept'     = 'application/vnd.github+json'
            }
            # 不写死版本号：asset 名形如 ffmpeg-9.1-essentials_build.zip，只认后缀
            $asset = $release.assets | Where-Object { $_.name -like '*-essentials_build.zip' } | Select-Object -First 1
            if (-not $asset) {
                Write-Warning "GitHub release $($release.tag_name) 里没有 *-essentials_build.zip。"
                return $null
            }
            Write-Host "GitHub 镜像：$($release.tag_name) / $($asset.name)（$([math]::Round($asset.size / 1MB, 1)) MB）"
            return $asset.browser_download_url
        }
        catch {
            Write-Warning "查 GitHub release 第 $attempt 次失败（$($_.Exception.Message)）"
            if ($attempt -lt 3) { Start-Sleep -Seconds 5 }
        }
    }
    return $null
}

# 没 token 的 API 是每 IP 每小时 60 次，Actions 的 IP 是共享的，偶尔就会撞 403。
# 这时退回「读跳转 + 按命名规律拼直链」：releases/latest 会跳到 /releases/tag/<tag>，
# asset 名一直是 ffmpeg-<tag>-essentials_build.zip；先 HEAD 探一下，探不到返回 $null。
function Get-GitHubMirrorUrlFromRedirect {
    try {
        $resp = Invoke-WebRequest -Uri 'https://github.com/GyanD/codexffmpeg/releases/latest' `
            -MaximumRedirection 0 -SkipHttpErrorCheck -UseBasicParsing -TimeoutSec 60
        $location = $resp.Headers['Location'] | Select-Object -First 1
        if (-not $location) { return $null }

        $tag = ($location.TrimEnd('/') -split '/')[-1]
        if (-not $tag) { return $null }
        $candidate = "https://github.com/GyanD/codexffmpeg/releases/download/$tag/ffmpeg-$tag-essentials_build.zip"
        $head = Invoke-WebRequest -Uri $candidate -Method Head -UseBasicParsing -TimeoutSec 60
        if ($head.StatusCode -ne 200) { return $null }

        Write-Host "GitHub 镜像（由 releases/latest 跳转推出）：$tag"
        return $candidate
    }
    catch {
        Write-Warning "从 releases/latest 推直链失败（$($_.Exception.Message)）"
        return $null
    }
}

# 本地已有可用的 ffmpeg 就跳过（-Force 例外）。判断只看「非空文件 + 能跑 + NOTICE 在」，
# 任一不满足都按没有处理，走正常下载路径补齐。
$existing = Join-Path $target 'ffmpeg.exe'
$noticeFile = Join-Path $licenses 'FFmpeg-NOTICE.txt'
if (-not $Force -and (Test-Path -LiteralPath $existing -PathType Leaf) -and
    (Get-Item -LiteralPath $existing).Length -gt 0 -and
    (Test-Path -LiteralPath $noticeFile -PathType Leaf)) {
    $runnable = $false
    try {
        # 截断的文件 / 半截下载会在这里失败；只吞这一个判断，不让它变成未处理异常
        & $existing -version *> $null
        $runnable = $LASTEXITCODE -eq 0
    }
    catch { $runnable = $false }
    if ($runnable) {
        $sizeMb = [math]::Round((Get-Item -LiteralPath $existing).Length / 1MB, 1)
        Write-Host "已有 ffmpeg（$sizeMb MB），跳过（要更新传 -Force）"
        exit 0
    }
    Write-Warning '现有 runtime\ffmpeg\ffmpeg.exe 跑不起来，按无效处理，重新下载。'
}

# 候选直链：显式 -Url 只用它；否则 GitHub 优先（API → 跳转），最后 gyan.dev 兜底
if ($Url) {
    $candidates = @($Url)
}
else {
    $mirror = Get-GitHubMirrorUrlFromApi
    if (-not $mirror) { $mirror = Get-GitHubMirrorUrlFromRedirect }
    if (-not $mirror) { Write-Warning 'GitHub 镜像拿不到，改用 gyan.dev。' }
    # 拿不到镜像时 $mirror 是 $null，这里顺手剔掉
    $candidates = @($mirror, $gyanUrl) | Where-Object { $_ }
}

New-Item -ItemType Directory -Path $temp -Force | Out-Null
try {
    $downloaded = $false
    $lastError = $null
    foreach ($candidate in $candidates) {
        # 每个来源重试三次：CI 上偶尔断流，重来一遍比整个 job 失败便宜
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            Write-Host "下载 $candidate …（约 100 MB，第 $attempt 次）"
            try {
                Invoke-WebRequest -Uri $candidate -OutFile $zip -UseBasicParsing -TimeoutSec 1800
                $downloaded = $true
                break
            }
            catch {
                $lastError = $_.Exception.Message
                Write-Warning "下载失败：$lastError"
                # 半个 zip 留着会骗过 Expand-Archive，删掉再试
                Remove-Item $zip -Force -ErrorAction SilentlyContinue
                if ($attempt -lt 3) { Start-Sleep -Seconds 5 }
            }
        }
        if ($downloaded) { break }
    }
    if (-not $downloaded) {
        throw "所有下载来源都失败（$($candidates -join ' / ')）：$lastError"
    }

    Expand-Archive -Path $zip -DestinationPath $extract -Force

    $exe = Get-ChildItem -Path $extract -Recurse -Filter 'ffmpeg.exe' |
        Where-Object { $_.DirectoryName -like '*\bin' } |
        Select-Object -First 1
    if (-not $exe) { throw "压缩包里没有 bin\ffmpeg.exe：$($candidates -join ' / ')" }

    New-Item -ItemType Directory -Path $target -Force | Out-Null
    New-Item -ItemType Directory -Path $licenses -Force | Out-Null
    Copy-Item $exe.FullName (Join-Path $target 'ffmpeg.exe') -Force

    # 版本串只用于 NOTICE，取不到也不该让整个下载失败
    $version = 'unknown'
    try {
        $first = (& (Join-Path $target 'ffmpeg.exe') -hide_banner -version 2>&1 | Select-Object -First 1)
        # 第一行是「ffmpeg version <版本> Copyright (c) …」：只取版本那个词，别把版权声明也写进 NOTICE
        if ($first) { $version = (($first -replace '^ffmpeg version ', '') -split '\s+')[0].Trim() }
    }
    catch { Write-Warning "读取 ffmpeg 版本失败：$($_.Exception.Message)" }

    $sizeMb = [math]::Round((Get-Item (Join-Path $target 'ffmpeg.exe')).Length / 1MB, 1)
    Write-Host "已更新 runtime\ffmpeg\ffmpeg.exe（版本 $version，$sizeMb MB）"

    # GPL：许可证 + 源码出处。版本变了这里也要跟着变，别让 NOTICE 落后于二进制。
    $notice = @"
FFmpeg（随包版本 $version）
===========================

本目录下的 ffmpeg.exe 是 gyan.dev「essentials」构建的未修改二进制（单文件、静态链接），
随 LTools 一起分发，供「录屏」功能抓帧编码（MP4 / GIF）使用。

许可证：GNU General Public License v3.0（FFmpeg 本体；该构建启用 --enable-gpl
        与 --enable-version3，libx264 同样是 GPL）
项目主页：https://ffmpeg.org/
预编译构建：https://www.gyan.dev/ffmpeg/builds/
        https://github.com/GyanD/codexffmpeg/releases（同一批构建的镜像）
对应源码：https://ffmpeg.org/download.html#get-sources（按上面的版本号取同一版本），
        https://code.videolan.org/videolan/x264（libx264）
        （亦可向 LTools 维护者索取该构建的完整源码）

更新方式：运行 tools/fetch-ffmpeg.ps1（先取 GitHub 镜像，失败再退回 gyan.dev，
只取 bin\ffmpeg.exe，并同步更新版本号与上述源码链接）。
"@
    Set-Content -Path (Join-Path $licenses 'FFmpeg-NOTICE.txt') -Value $notice -Encoding utf8
}
finally {
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}
