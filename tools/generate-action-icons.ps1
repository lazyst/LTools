# 生成动作内置图标资源 Themes\ActionIcons.xaml（60 个语义键，Phosphor Icons Bold，MIT）。
#
#   pwsh -File tools\generate-action-icons.ps1
#   pwsh -File tools\generate-action-icons.ps1 -SourceDir <本地 SVG 目录>
#
# 来源：https://github.com/phosphor-icons/core（commit 2b75f3ad12b420c9504ef05df8d2564a28f8500e，
# assets/bold/*-bold.svg，MIT，许可与出处见 licenses\Phosphor-NOTICE.txt）。
# 每个 SVG 的 256×256 viewBox 路径写成 <Geometry>（WPF 运行时即 StreamGeometry），
# 由 ActionIconResolver 解析；运行时不再解析 SVG。产物是 XML 文本，直接进仓库。
# 键名与顺序必须与 Features\IconCatalog.cs 的 60 个键一致（--selftest 会核对）。

[CmdletBinding()]
param(
    # 固定上游 commit，别跟 main 漂移；升级时改这里并同步 NOTICE。
    [string] $Ref = '2b75f3ad12b420c9504ef05df8d2564a28f8500e',
    # 给了就从本地取（支持 NN-key.svg 或 <asset>-bold.svg），不联网。
    [string] $SourceDir = ''
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$outPath = Join-Path $root 'Themes\ActionIcons.xaml'
$baseUrl = "https://raw.githubusercontent.com/phosphor-icons/core/$Ref/assets/bold"

# IconCatalog 的 60 个键（顺序固定）→ Phosphor 官方资产名（Bold 文件名 = <asset>-bold.svg）。
$assets = [ordered]@{
    app        = 'app-window'
    file       = 'file-text'
    folder     = 'folder'
    link       = 'link'
    terminal   = 'terminal-window'
    script     = 'code'
    note       = 'note-pencil'
    search     = 'magnifying-glass'
    magnifier  = 'magnifying-glass-plus'
    pin        = 'push-pin'
    help       = 'question'
    settings   = 'gear'
    composite  = 'repeat'
    sub        = 'books'
    send       = 'paper-plane-tilt'
    keyboard   = 'keyboard'
    mouse      = 'mouse'
    window     = 'browser'
    record     = 'record'
    play       = 'play'
    pause      = 'pause'
    stop       = 'stop'
    return     = 'key-return'
    home       = 'house'
    back       = 'arrow-left'
    forward    = 'arrow-right'
    up         = 'arrow-up'
    refresh    = 'arrow-clockwise'
    globe      = 'globe'
    star       = 'star'
    calculator = 'calculator'
    calendar   = 'calendar-blank'
    clock      = 'clock'
    camera     = 'camera'
    mail       = 'envelope'
    contact    = 'user'
    phone      = 'phone'
    message    = 'chat-circle'
    music      = 'music-note'
    video      = 'video-camera'
    image      = 'image'
    print      = 'printer'
    download   = 'download-simple'
    upload     = 'upload-simple'
    save       = 'floppy-disk'
    delete     = 'trash'
    add        = 'plus'
    edit       = 'pencil'
    copy       = 'copy'
    paste      = 'clipboard'
    filter     = 'funnel'
    text       = 'text-aa'
    clickText  = 'cursor-click'
    confirm    = 'check'
    power      = 'power'
    noteRead   = 'book-open'
    list       = 'list-bullets'
    panel      = 'grid-four'
    stash      = 'archive'
    backup     = 'database'
}

if ($assets.Count -ne 60) { throw "映射表应为 60 个键，实际 $($assets.Count)" }

$lines = New-Object System.Collections.Generic.List[string]
$index = 0
foreach ($key in $assets.Keys) {
    $index++
    $asset = $assets[$key]
    $svg = $null

    if ($SourceDir) {
        $candidates = @(
            (Join-Path $SourceDir ('{0:00}-{1}.svg' -f $index, $key)),
            (Join-Path $SourceDir ($asset + '-bold.svg'))
        )
        $file = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $file) { throw "SourceDir 里找不到 $key 的 SVG：$($candidates -join ' / ')" }
        $svg = [System.IO.File]::ReadAllText($file)
    }
    else {
        $url = "$baseUrl/$asset-bold.svg"
        $svg = (Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 30).Content
        if ($svg -is [byte[]]) { $svg = [System.Text.Encoding]::UTF8.GetString($svg) }
    }

    if ($svg -notmatch 'viewBox="0 0 256 256"') { throw "$key（$asset）不是预期的 256×256 viewBox" }
    $matches = [regex]::Matches($svg, '<path\b[^>]*\sd="([^"]+)"')
    if ($matches.Count -eq 0) { throw "${key}（${asset}）里找不到 <path d=`"...`">" }
    $data = ($matches | ForEach-Object { $_.Groups[1].Value }) -join ' '
    $escaped = [System.Security.SecurityElement]::Escape($data)
    $lines.Add("    <Geometry x:Key=`"$key`">$escaped</Geometry>")
}

$header = @"
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">

    <!--
        动作内置图标几何：60 个语义键（顺序与 Features\IconCatalog.cs 一致），Phosphor Icons Bold。
        来源：https://github.com/phosphor-icons/core commit $Ref（MIT）。
        许可与出处见 licenses\Phosphor-NOTICE.txt。
        本文件由 tools\generate-action-icons.ps1 生成，别手改；路径为 256×256 viewBox，
        由 ActionIconResolver 转成冻结的 StreamGeometry（FillRule=Nonzero）并按方形尺寸绘制。
    -->
"@

$text = $header + "`r`n" + ($lines -join "`r`n") + "`r`n</ResourceDictionary>`r`n"
[System.IO.File]::WriteAllText($outPath, $text, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "已生成 $outPath（$index 个图标）"
