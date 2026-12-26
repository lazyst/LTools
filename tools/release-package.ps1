# 发布包自测、白名单组装与确定性校验（release.yml 用；本地也可直接跑）。
#   ./tools/release-package.ps1 -Phase Selftest
#   ./tools/release-package.ps1 -Phase Pack -Version v2.6.84
#
# 布局约定：
# - publish（数据根）根部只允许两样东西：app/ 目录与单文件入口启动器 LTools.exe；
#   全部实际程序文件在 publish/app/ 下并带 LTools.app.json，数据根根部不允许散落 dll / json / 运行期数据。
# - publish 只作为「用户最终拿到的二进制」被直接自测；自测的数据根由 LTools 自己隔离到 %TEMP%，
#   这里再比对自测前后的目录快照，publish 必须零新增、零改动、零运行期数据。
# - staging 按白名单组装应用文件，空语言目录 / 运行期目录不进包；最终压缩包只有 LTools/LTools.exe + LTools/app/...。
# - zip 与 7z 生成后逐条检查包内路径，出现根级散落文件、configs / logs / actions / ai / cache / staging 等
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

$AppDirName = 'app'
$AppLayoutMarker = 'LTools.app.json'
$RootLauncherName = 'LTools.exe'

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

# publish/app 中允许进入发布包的非空顶层目录；空目录（如清理卫星程序集后留下的语言目录）不进包。
$AllowedAppDirs = @(
    'Assets', 'browser-extension', 'Icon', 'licenses', 'runtime', 'zh-Hans'
)

$RequireEntries = @(
    'LTools.exe', 'UiHost.exe', 'LTools.ScriptHost.exe', 'LTools.BrowserHost.exe',
    'LTools.example.json', $AppLayoutMarker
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

function Assert-PublishLayout([string]$Root, [string]$Label) {
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
        throw "$Label 目录不存在：$Root"
    }
    $rootFull = (Get-FullPath $Root).TrimEnd('\')
    $entries = @(Get-ChildItem -LiteralPath $rootFull -Force)
    $appEntry = @($entries | Where-Object { $_.PSIsContainer -and $_.Name -ieq $AppDirName })
    $launcherEntry = @($entries | Where-Object { -not $_.PSIsContainer -and $_.Name -ieq $RootLauncherName })
    if ($entries.Count -ne 2 -or $appEntry.Count -ne 1 -or $launcherEntry.Count -ne 1) {
        $names = ($entries | ForEach-Object { $_.Name }) -join ', '
        throw "$Label 必须且只能有 $AppDirName/ 目录与 $RootLauncherName 启动器（其余文件 / 目录不得散落在根部）：实际 [$names]"
    }
    if ($launcherEntry[0].Length -le 0) {
        throw "$Label 根部启动器 $RootLauncherName 是空文件"
    }

    $appDir = Join-Path $rootFull $AppDirName
    Assert-CleanTree $appDir "$Label/$AppDirName"

    foreach ($required in $RequireEntries) {
        $file = Join-Path $appDir $required
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "$Label/$AppDirName 缺少必需文件：$required"
        }
    }

    Get-ChildItem -LiteralPath $appDir -Directory -Force | ForEach-Object {
        if ($AllowedAppDirs -contains $_.Name) { return }
        if (Get-ChildItem -LiteralPath $_.FullName -Recurse -Force -File | Select-Object -First 1) {
            throw "$Label/$AppDirName 出现未登记的顶层目录「$($_.Name)」且非空：确认它是否随包资源，是则更新 tools/release-package.ps1 白名单，否则从发布目录清理掉。"
        }
    }

    return $appDir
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
    $seenRootLauncher = $false

    foreach ($entry in $Entries) {
        if ([string]::IsNullOrWhiteSpace($entry)) { continue }
        $raw = $entry -replace '/', '\'
        $isDirEntry = $raw.EndsWith('\')
        $path = $raw.TrimEnd('\')
        if ($path.Length -eq 0 -or $path -ieq 'LTools') { continue }
        if (-not $path.StartsWith('LTools\', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "$Label 条目不在 LTools\ 下：$entry"
        }
        $rel = $path.Substring(7)
        if ($rel.Length -eq 0) { continue }

        if ($rel -ieq $AppDirName) { continue }
        if ($rel -ieq $RootLauncherName) {
            if ($isDirEntry) { throw "$Label 根级 $RootLauncherName 必须是启动器文件，不能是目录：$entry" }
            $seenRootLauncher = $true
            continue
        }
        if (-not $rel.StartsWith($AppDirName + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "$Label 出现 LTools\ 根级散落条目（只允许 LTools\$RootLauncherName 与 LTools\$AppDirName\ 程序文件）：$entry"
        }
        if (-not $isDirEntry) { [void]$seen.Add($rel) }

        $inside = $rel.Substring($AppDirName.Length + 1)
        if ($inside.Length -eq 0) { continue }
        $first = ($inside -split '\\', 2)[0]
        if ($RuntimeDirs -contains $first) {
            [void]$violations.Add($inside)
            continue
        }
        if (($inside.IndexOf('\') -lt 0) -and
            (($RuntimeRootFiles -contains $inside) -or ($inside -match '^LTools\.json(\.|$)'))) {
            [void]$violations.Add($inside)
            continue
        }
        $leaf = [System.IO.Path]::GetFileName($inside)
        if (Get-TempFilePatternMatch $leaf) {
            [void]$violations.Add($inside)
        }
    }

    if ($violations.Count -gt 0) {
        throw "$Label 含运行期 / 配置 / 日志数据，拒绝发布：`n  - $($violations -join "`n  - ")"
    }
    if (-not $seenRootLauncher) {
        throw "$Label 缺少根级入口启动器：LTools\$RootLauncherName"
    }
    foreach ($required in $RequireEntries) {
        $expected = "$AppDirName\$required"
        if (-not $seen.Contains($expected)) {
            throw "$Label 缺少必需文件：$expected"
        }
    }
}

function Invoke-Selftest {
    $publish = Get-FullPath $PublishDir
    $appDir = Assert-PublishLayout $publish 'publish'
    $exe = Join-Path $appDir 'LTools.exe'

    $before = Get-TreeSnapshot $publish
    $report = Join-Path $env:TEMP 'ltools-selftest/report.txt'
    Remove-Item -LiteralPath $report -Force -ErrorAction SilentlyContinue

    Write-Host "自测发布目录二进制：$exe（数据根隔离到 %TEMP%\ltools-selftest；发布布局 app/）"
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
    [void](Assert-PublishLayout $publish 'publish（自测后）')
    Write-Host '发布目录自测通过：publish 零新增 / 零改动 / 零运行期数据'
}

function Invoke-Pack {
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw 'Pack 阶段必须传 -Version（如 v2.6.84；CI 取 GITHUB_REF_NAME）'
    }
    $publish = Get-FullPath $PublishDir
    $sourceApp = Assert-PublishLayout $publish 'publish'

    $stagingRoot = Get-FullPath $StagingDir
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
    $stageDataRoot = Join-Path $stagingRoot 'LTools'
    $stageApp = Join-Path $stageDataRoot $AppDirName
    New-Item -ItemType Directory -Path $stageApp -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $publish $RootLauncherName) -Destination (Join-Path $stageDataRoot $RootLauncherName)

    # 白名单组装：程序目录根级文件全保留（运行期文件已被 Assert-PublishLayout 拦住），
    # 非空目录只拷明确登记的随包资源；出现未登记的非空顶层目录就报错，防新运行期目录混入。
    Get-ChildItem -LiteralPath $sourceApp -File -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $stageApp $_.Name)
    }
    foreach ($name in $AllowedAppDirs) {
        $src = Join-Path $sourceApp $name
        if (Test-Path -LiteralPath $src -PathType Container) {
            Copy-Item -LiteralPath $src -Destination (Join-Path $stageApp $name) -Recurse
        }
    }
    Get-ChildItem -LiteralPath $sourceApp -Directory -Force | ForEach-Object {
        if ($AllowedAppDirs -contains $_.Name) { return }
        if (Get-ChildItem -LiteralPath $_.FullName -Recurse -Force -File | Select-Object -First 1) {
            throw "发布目录出现未登记的顶层目录「$($_.Name)」且非空：确认它是否随包资源，是则更新 tools/release-package.ps1 白名单，否则从发布目录清理掉。"
        }
    }
    [void](Assert-PublishLayout $stageDataRoot 'staging/LTools')

    $outDir = Get-FullPath $OutputDir
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    $zipPath = Join-Path $outDir "LTools-$Version-win-x64.zip"
    $sevenPath = Join-Path $outDir "LTools-$Version-win-x64.7z"
    Remove-Item -LiteralPath $zipPath, $sevenPath -Force -ErrorAction SilentlyContinue

    Compress-Archive -LiteralPath $stageDataRoot -DestinationPath $zipPath -CompressionLevel Optimal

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
    Write-Host "打包与校验通过：zip / 7z 均只含 LTools/$RootLauncherName 与 LTools/$AppDirName/ 发布文件，无运行期数据、无根级散落文件"
}

if ($Phase -eq 'Selftest') {
    Invoke-Selftest
} else {
    Invoke-Pack
}
