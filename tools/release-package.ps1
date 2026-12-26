# 发布包自测、白名单组装与确定性校验（release.yml 用；本地也可直接跑）。
#   ./tools/release-package.ps1 -Phase Selftest
#   ./tools/release-package.ps1 -Phase Pack -Version v2.6.84
#
# 约束：
# - publish 只作为「用户最终拿到的二进制」被直接自测；自测的数据根由 LTools 自己隔离到 %TEMP%，
#   这里再比对自测前后的目录快照，publish 必须零新增、零改动、零运行期数据。
# - staging 只按白名单组装应用文件，空语言目录 / 运行期目录不进包。
# - zip 与 7z 生成后逐条检查包内路径，出现 configs / logs / actions / ai / cache / staging 等
#   运行期路径或临时文件直接失败，不依赖人工记得清理。
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Selftest', 'Pack')]
    [string]$Phase,

    [string]$PublishDir = 'publish',
    [string]$Version = '',
    [string]$OutputDir = '.',
    [string]$StagingDir = 'obj/release-package/staging'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# 数据根下的运行期目录（与 Core/AppPaths.cs 的属性一一对应；新增用户数据目录时同步这里）。
$RuntimeDirs = @(
    'configs', 'logs', 'actions', 'ai', 'api', 'staging', 'ui-host', 'cache', 'browser',
    'pins', 'captures', 'state', 'trash', 'subactions', 'guides', 'share', 'resources',
    'backups', 'ocr-models', 'icons', '速记'
)

# 数据根下由运行期生成的根级文件 / 旧配置锚点。
$RuntimeRootFiles = @(
    'LTools.json', 'CapsLock++.json', 'browser-host.json', 'disable-auto-trigger.txt'
)

# publish 中允许进入发布包的非空顶层目录；空目录（如清理卫星程序集后留下的语言目录）不进包。
$AllowedPublishDirs = @(
    'Assets', 'browser-extension', 'Icon', 'licenses', 'runtime', 'zh-Hans'
)

$RequireEntries = @(
    'LTools.exe', 'UiHost.exe', 'LTools.ScriptHost.exe', 'LTools.BrowserHost.exe', 'LTools.example.json'
)

function Get-FullPath([string]$Path) {
    return [System.IO.Path]::GetFullPath($Path)
}

function Get-TempFilePatternMatch([string]$Name) {
    return $Name -match '\.(tmp|log)$' -or $Name -match '\.(bad|bak)(-|\.|$)'
}

function Get-TreeViolations([string]$Root) {
    $violations = [System.Collections.Generic.SortedSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $rootFull = (Get-FullPath $Root).TrimEnd('\')

    foreach ($name in $RuntimeDirs) {
        if (Test-Path -LiteralPath (Join-Path $rootFull $name)) {
            [void]$violations.Add("$name/")
        }
    }

    Get-ChildItem -LiteralPath $rootFull -Force | Where-Object { -not $_.PSIsContainer } | ForEach-Object {
        $n = $_.Name
        if (($RuntimeRootFiles -contains $n) -or ($n -match '^LTools\.json(\.|$)') -or (Get-TempFilePatternMatch $n)) {
            [void]$violations.Add($n)
        }
    }

    Get-ChildItem -LiteralPath $rootFull -Recurse -Force -File | ForEach-Object {
        if (Get-TempFilePatternMatch $_.Name) {
            [void]$violations.Add($_.FullName.Substring($rootFull.Length + 1))
        }
    }

    return @($violations)
}

function Assert-CleanTree([string]$Root, [string]$Label) {
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
        throw "$Label 目录不存在：$Root"
    }
    $violations = @(Get-TreeViolations $Root)
    if ($violations.Count -gt 0) {
        throw "$Label 含运行期 / 配置 / 日志数据，拒绝继续：`n  - $($violations -join "`n  - ")"
    }
}

function Get-TreeSnapshot([string]$Root) {
    $rootFull = (Get-FullPath $Root).TrimEnd('\')
    $items = foreach ($item in Get-ChildItem -LiteralPath $rootFull -Recurse -Force | Sort-Object FullName) {
        $rel = $item.FullName.Substring($rootFull.Length + 1)
        if ($item.PSIsContainer) {
            "D|$rel"
        } else {
            "F|$rel|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)"
        }
    }
    return @($items)
}

function Assert-ArchiveEntries([string[]]$Entries, [string]$Label) {
    $violations = [System.Collections.Generic.SortedSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    foreach ($entry in $Entries) {
        if ([string]::IsNullOrWhiteSpace($entry)) { continue }
        $path = ($entry -replace '/', '\').TrimEnd('\')
        if ($path.Length -eq 0 -or $path -ieq 'LTools') { continue }
        if (-not $path.StartsWith('LTools\', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "$Label 条目不在 LTools\ 下：$entry"
        }
        $rel = $path.Substring(7)
        if ($rel.Length -eq 0) { continue }
        [void]$seen.Add($rel)

        $first = ($rel -split '\\', 2)[0]
        if ($RuntimeDirs -contains $first) {
            [void]$violations.Add($rel)
            continue
        }
        if (($rel.IndexOf('\') -lt 0) -and (($RuntimeRootFiles -contains $rel) -or ($rel -match '^LTools\.json(\.|$)'))) {
            [void]$violations.Add($rel)
            continue
        }
        $leaf = [System.IO.Path]::GetFileName($rel)
        if (Get-TempFilePatternMatch $leaf) {
            [void]$violations.Add($rel)
        }
    }

    if ($violations.Count -gt 0) {
        throw "$Label 含运行期 / 配置 / 日志数据，拒绝发布：`n  - $($violations -join "`n  - ")"
    }
    foreach ($required in $RequireEntries) {
        if (-not $seen.Contains($required)) {
            throw "$Label 缺少必需文件：$required"
        }
    }
}

function Invoke-Selftest {
    $publish = Get-FullPath $PublishDir
    Assert-CleanTree $publish 'publish'
    $exe = Join-Path $publish 'LTools.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "发布目录缺少 LTools.exe：$exe"
    }

    $before = Get-TreeSnapshot $publish
    $report = Join-Path $env:TEMP 'ltools-selftest/report.txt'
    Remove-Item -LiteralPath $report -Force -ErrorAction SilentlyContinue

    Write-Host "自测发布目录二进制：$exe（数据根隔离到 %TEMP%\\ltools-selftest）"
    $proc = Start-Process -FilePath $exe -ArgumentList '--selftest' -Wait -PassThru -NoNewWindow
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
    if ($proc.ExitCode -ne 0) {
        throw "selftest 失败（退出码 $($proc.ExitCode)）"
    }

    $after = Get-TreeSnapshot $publish
    $diff = @(Compare-Object -ReferenceObject $before -DifferenceObject $after)
    if ($diff.Count -gt 0) {
        $detail = ($diff | Select-Object -First 20 | ForEach-Object {
            "$($_.SideIndicator) $($_.InputObject)"
        }) -join "`n  "
        throw "自测改动了待打包的发布目录（发布目录必须与自测前逐文件一致）：`n  $detail"
    }
    Assert-CleanTree $publish 'publish（自测后）'
    Write-Host '发布目录自测通过：publish 零新增 / 零改动 / 零运行期数据'
}

function Invoke-Pack {
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw 'Pack 阶段必须传 -Version（如 v2.6.84；CI 取 GITHUB_REF_NAME）'
    }
    $publish = Get-FullPath $PublishDir
    Assert-CleanTree $publish 'publish'

    $stagingRoot = Get-FullPath $StagingDir
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
    $stageApp = Join-Path $stagingRoot 'LTools'
    New-Item -ItemType Directory -Path $stageApp -Force | Out-Null

    # 白名单组装：根级发布文件全保留（运行期文件已被 Assert-CleanTree 拦住），
    # 非空目录只拷明确登记的随包资源；出现未登记的非空顶层目录就报错，防新运行期目录混入。
    Get-ChildItem -LiteralPath $publish -File -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $stageApp $_.Name)
    }
    foreach ($name in $AllowedPublishDirs) {
        $src = Join-Path $publish $name
        if (Test-Path -LiteralPath $src -PathType Container) {
            Copy-Item -LiteralPath $src -Destination (Join-Path $stageApp $name) -Recurse
        }
    }
    Get-ChildItem -LiteralPath $publish -Directory -Force | ForEach-Object {
        if ($AllowedPublishDirs -contains $_.Name) { return }
        if (Get-ChildItem -LiteralPath $_.FullName -Recurse -Force -File | Select-Object -First 1) {
            throw "发布目录出现未登记的顶层目录「$($_.Name)」且非空：确认它是否随包资源，是则更新 tools/release-package.ps1 白名单，否则从 publish 清理掉。"
        }
    }
    Assert-CleanTree $stageApp 'staging/LTools'

    $outDir = Get-FullPath $OutputDir
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    $zipPath = Join-Path $outDir "LTools-$Version-win-x64.zip"
    $sevenPath = Join-Path $outDir "LTools-$Version-win-x64.7z"
    Remove-Item -LiteralPath $zipPath, $sevenPath -Force -ErrorAction SilentlyContinue

    Compress-Archive -LiteralPath $stageApp -DestinationPath $zipPath -CompressionLevel Optimal

    $sevenZip = @("$env:ProgramFiles\7-Zip\7z.exe", "${env:ProgramFiles(x86)}\7-Zip\7z.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $sevenZip) { $sevenZip = '7z' }
    Push-Location $stagingRoot
    try {
        & $sevenZip a -t7z -mx=6 -ms=on -mmt=on $sevenPath 'LTools' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "7z 打包失败（退出码 $LASTEXITCODE）" }
    }
    finally {
        Pop-Location
    }

    # 压缩包生成后再逐条检查包内路径：staging 干净不等于包一定干净，两个包都验。
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $zipEntries = @($zip.Entries | ForEach-Object { $_.FullName })
    }
    finally {
        $zip.Dispose()
    }
    Assert-ArchiveEntries $zipEntries "zip($Version)"

    $sevenEntries = @(& $sevenZip l -ba -slt $sevenPath | Where-Object { $_ -like 'Path = *' } |
        ForEach-Object { $_.Substring(7) })
    if ($LASTEXITCODE -ne 0) { throw "7z 列表读取失败（退出码 $LASTEXITCODE）" }
    Assert-ArchiveEntries $sevenEntries "7z($Version)"

    Get-Item -LiteralPath $zipPath, $sevenPath | Format-List Name, Length
    Write-Host "打包与校验通过：zip / 7z 均只含发布文件，无运行期数据"
}

if ($Phase -eq 'Selftest') {
    Invoke-Selftest
} else {
    Invoke-Pack
}
