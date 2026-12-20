<#
Package a clean, self-contained QQ-group player release ZIP of SpireAdvisor (non-broadcast edition)
at dist\SpireAdvisor-v<Version>-STS2-v0.115.0.zip.

By default, produces a slim weight-free archive (no *.pt files bundled; leaves a clear placeholder
in models\ instructing players to drop downloaded .pt weights there). Pass -IncludeModels to bundle
local .pt weights explicitly.

NEVER modifies any Slay the Spire 2 installation or running processes.

Usage:
    # Default slim release ZIP (without .pt weights)
    powershell -ExecutionPolicy Bypass -File scripts\package_release_zip.ps1

    # Optional: include .pt weights explicitly
    powershell -ExecutionPolicy Bypass -File scripts\package_release_zip.ps1 -IncludeModels -ModelsSourceDir <dir>
#>
param(
    [switch]$NoBuild,
    [switch]$IncludeModels,
    [string]$ModelsSourceDir = "",
    [string[]]$ModelFiles = @(
        "IRONCLAD-s49r4-h18-v97070-ema.pt",
        "SILENT-s59r4-h18-v244774-ema.pt",
        "DEFECT-s48d12-h15-v104813-ema.pt",
        "REGENT-s58r4-h15-v64618-ema.pt",
        "NECROBINDER-s50r4-h12-v107696-ema.pt",
        "FOOL-s44fr4-h15-v255133-ema.pt"
    )
)

$ErrorActionPreference = 'Stop'
$repoDir = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$buildScript = Join-Path $PSScriptRoot 'build_mod.ps1'
$manifest = Get-Content -LiteralPath (Join-Path $repoDir 'mod\SpireAdvisor.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$ver = $manifest.version
$gameVer = "v$($manifest.min_game_version)"
$pkgName = "SpireAdvisor-v$ver-STS2-$gameVer"

$distRoot = Join-Path $repoDir 'dist'
$modDist = Join-Path $distRoot 'SpireAdvisor'
$stageRoot = Join-Path $distRoot "_stage_$pkgName"
$pkgDir = Join-Path $stageRoot $pkgName
$zipPath = Join-Path $distRoot "$pkgName.zip"

if (-not $NoBuild) {
    & $buildScript
    if ($LASTEXITCODE -ne 0) { throw "build_mod.ps1 failed" }
}

$requiredBundledFiles = @(
    'SpireAdvisor.dll',
    'SpireAdvisor.json',
    'vocab\vocab.json',
    'vocab\catalog.json',
    'vocab\removal-ratings.json',
    'vocab\fair-localization-eng.json',
    'vocab\v01131\vocab.json',
    'vocab\v01131\catalog.json',
    'vocab\v01131\removal-ratings.json',
    'server\advisor_server.py',
    'server\infer.py',
    'server\mirror_probe.py',
    'server\protocol.py',
    'server\ux_guard.py',
    'server\requirements.txt',
    'server\start_server.ps1',
    'server\start_server.sh',
    'server\spire\structured_obs.py',
    'server\spire\public_inputs_v2.py',
    'server\spire\pubv2_rms.py',
    'server\spire\fool_mech.py',
    'server\spire\crystal_mech.py',
    'server\spire\crystal_mech_v2.py',
    'server\spire\class_deck_mech.py',
    'server\spire\combat_tactical_v2.py',
    'server\spire\pile_forecast_v1.py',
    'server\spire\pile_forecast_v2.py',
    'server\spire\macro_obs_v1.py',
    'server\spire\macro_pubrun_fix_v1.py',
    'server\spire\calc5_inputs.py',
    'server\spire\calc6_inputs.py',
    'server\spire\calc6r6_inputs_v1.py',
    'server\spire\draw_top_select_v1.py',
    'server\spire\dominated_and_power_first_v1.py',
    'server\spire\enchant_select_v1.py',
    'server\spire\orb_control_v1.py',
    'server\spire\fool_control_v1.py',
    'server\spire\defect_detail_v1.py',
    'server\spire\ironclad_control_v1.py',
    'server\spire\ironclad_control_v2.py',
    'server\spire\silent_control_v1.py',
    'server\spire\silent_control_v2.py',
    'server\spire\regent_control_v1.py',
    'server\spire\regent_control_v2.py',
    'server\spire\necro_control_v1.py',
    'server\spire\necro_control_v2.py'
)

foreach ($relReq in $requiredBundledFiles) {
    $req = Join-Path $modDist $relReq
    if (-not (Test-Path -LiteralPath $req)) {
        throw "Missing built mod output: $req"
    }
}

if (Test-Path -LiteralPath $stageRoot) { Remove-Item -LiteralPath $stageRoot -Recurse -Force }
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

New-Item -ItemType Directory -Force -Path `
    (Join-Path $pkgDir 'mod\SpireAdvisor\vocab'), `
    (Join-Path $pkgDir 'server\spire'), `
    (Join-Path $pkgDir 'vocab'), `
    (Join-Path $pkgDir 'vocab\v01131'), `
    (Join-Path $pkgDir 'models') | Out-Null

# 1. Mod payload (ready to copy directly into <GameDir>\mods\SpireAdvisor\ — includes bundled server/ & full vocab/ for auto-start!)
Copy-Item -Path (Join-Path $modDist '*') -Destination (Join-Path $pkgDir 'mod\SpireAdvisor') -Recurse -Force

# 2. Lean non-broadcast Python inference server (strictly clean source files, zero __pycache__/logs)
$serverSrc = Join-Path $repoDir 'server'
foreach ($f in @('advisor_server.py', 'infer.py', 'mirror_probe.py', 'protocol.py', 'ux_guard.py', 'requirements.txt', 'start_server.ps1', 'start_server.sh')) {
    Copy-Item -LiteralPath (Join-Path $serverSrc $f) -Destination (Join-Path $pkgDir "server\$f")
}
Get-ChildItem -LiteralPath (Join-Path $serverSrc 'spire') -Filter '*.py' -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $pkgDir "server\spire\$($_.Name)")
}

# 3. Full v0.114.0 vocab + catalog + removal-ratings + fair-localization-eng,
#    PLUS v0.113.1 compatibility vocab/catalog/removal-ratings (required for GitHub spirenet v1.0/v1.1 weights!)
$vocabSrc = Join-Path $repoDir 'vocab'
foreach ($f in @('vocab.json', 'catalog.json', 'removal-ratings.json', 'fair-localization-eng.json')) {
    $srcFile = Join-Path $vocabSrc $f
    if (-not (Test-Path -LiteralPath $srcFile)) { throw "Missing vocab file: $srcFile" }
    Copy-Item -LiteralPath $srcFile -Destination (Join-Path $pkgDir "vocab\$f")
}
$vocab1131Src = Join-Path $vocabSrc 'v01131'
foreach ($f in @('vocab.json', 'catalog.json', 'removal-ratings.json')) {
    $srcFile = Join-Path $vocab1131Src $f
    if (-not (Test-Path -LiteralPath $srcFile)) { throw "Missing v0.113.1 compat vocab file: $srcFile" }
    Copy-Item -LiteralPath $srcFile -Destination (Join-Path $pkgDir "vocab\v01131\$f")
}

# 4. Models directory: weight-free placeholder by default (pass -IncludeModels to bundle .pt weights)
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$crlf = "`r`n"

$modelsPlaceholder = @(
    '请将下载好的模型权重文件（.pt）直接放入本目录（models\）或游戏内 HUD「打开模型目录」指向的目录即可自动识别：',
    '',
    '  - 本版本（v1.9.1 多人适配版，基于上游 v1.9.0，适配游戏 v0.115.0）保持全部现有 SpireNet 权重 100% 兼容（词表与模型 ID 无破坏性变更），完整支持 Calc6r6（reset_flags=268434203，34 张表）、全 6 角色 1207 专精控制（v2.2 / Calc6r4 / 134216475）与恐惧模式（Dread）权重：',
    '      六角色推荐 EMA 权重（v2.2）：DEFECT-s48d12-h15-v104813-ema.pt / SILENT-s59r4-h18-v244774-ema.pt /',
    '      REGENT-s58r4-h15-v64618-ema.pt / NECROBINDER-s50r4-h12-v107696-ema.pt / IRONCLAD-s49r4-h18-v97070-ema.pt / FOOL-s44fr4-h15-v255133-ema.pt',
    '      同时支持最新 Calc6r6 及恐惧模式（Dread）权重，标准/恐惧自动双向热切换',
    '  - 100% 向后兼容 1130all（Calc3/Calc4）、GitHub SpireNet v2.0 / v2.1 权重及旧版 v1.1（rf=795，已内置 v0.113.1 兼容表），发布页：',
    '      https://github.com/YuuLuo/spirenet/releases',
    '  - 支持同角色同时放入 1 个标准权重与 1 个恐惧权重，自动模式会按当前对局自动匹配（也可在 F11 设置菜单中手动固定）。',
    '',
    '提示：本目录支持同时放入全部 6 个角色的 .pt 权重，且支持运行时热添加新角色权重，',
    '开局选对应角色与模式时会自动热切换模型并动态协商观测协议（795 / 6939 / 16775963 / 33553179 / 67107611 / 134216475 / 268434203），无需手动改配置或重启服务！'
) -join $crlf
[IO.File]::WriteAllText((Join-Path $pkgDir 'models\请把权重放这里.txt'), $modelsPlaceholder + $crlf, $utf8NoBom)

$bundledModels = @()
if ($IncludeModels) {
    foreach ($mf in $ModelFiles) {
        $cand = $null
        $repoModel = Join-Path $repoDir "models\$mf"
        if (Test-Path -LiteralPath $repoModel) {
            $cand = $repoModel
        } elseif ($ModelsSourceDir -and (Test-Path -LiteralPath (Join-Path $ModelsSourceDir $mf))) {
            $cand = Join-Path $ModelsSourceDir $mf
        }
        if ($cand) {
            Copy-Item -LiteralPath $cand -Destination (Join-Path $pkgDir "models\$mf")
            $bundledModels += $mf
        } else {
            Write-Warning "Model checkpoint not found (skipped): $mf"
        }
    }
}

# 5. Top-level docs & convenient double-click Windows launchers
# IMPORTANT: Keep ALL .bat files strictly 100% pure ASCII (zero non-ASCII bytes and no chcp 65001)
# to avoid the notorious Windows cmd.exe UTF-8 multibyte seek bug (where cmd.exe skips into the middle
# of a Chinese echo line and tries to execute Chinese text as a command on CP936/CP437 Windows).
# All Chinese banners, window titles, and guidance are rendered cleanly by server\start_server.ps1.
Copy-Item -LiteralPath (Join-Path $repoDir 'README.md') -Destination (Join-Path $pkgDir 'README.md')
Copy-Item -LiteralPath (Join-Path $repoDir 'LICENSE') -Destination (Join-Path $pkgDir 'LICENSE')

$asciiEnc = [System.Text.Encoding]::ASCII
function Write-PureAsciiBat {
    param([string]$Path, [string[]]$Lines)
    $text = ($Lines -join $crlf) + $crlf
    foreach ($ch in $text.ToCharArray()) {
        if ([int]$ch -ge 128) {
            throw "Non-ASCII character U+$(([int]$ch).ToString('X4')) detected in batch launcher: $Path"
        }
    }
    [IO.File]::WriteAllText($Path, $text, $asciiEnc)
}

$batAuto = @(
    '@echo off',
    'setlocal',
    'pushd "%~dp0"',
    'set "PS_EXE=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"',
    'if not exist "%PS_EXE%" set "PS_EXE=powershell.exe"',
    '"%PS_EXE%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0server\start_server.ps1" %*',
    'set "EXIT_CODE=%ERRORLEVEL%"',
    'popd',
    'if not "%EXIT_CODE%"=="0" (',
    '    echo.',
    '    echo [SpireAdvisor] Server exited with code %EXIT_CODE%. Please review the messages above.',
    '    pause',
    ')',
    'endlocal & exit /b %EXIT_CODE%'
)
Write-PureAsciiBat -Path (Join-Path $pkgDir '启动推理服务.bat') -Lines $batAuto

$modelsSection = if ($bundledModels.Count -gt 0) {
    $lines = ($bundledModels | ForEach-Object { "  - $_" }) -join "`n"
@"
本包已内置以下模型权重（models/ 目录）：
$lines
"@
} else {
@"
本压缩包【不含 .pt 模型权重文件】，请将下载好的角色权重直接放入模型目录即可自动识别：
  1) 全 6 角色最新 SpireNet v2.2（1207 控制架构）与 Calc6r6 / 恐惧模式（Dread）19M EMA 权重（兼容游戏 v0.115.0 / v0.114.0）：
       支持 铁甲战士 / 静默猎手 / 故障机器人 / 储君 / 亡灵契约师 / 愚者 全部标准与恐惧模式权重，
       同角色同时存放标准与恐惧权重时会自动按当前对局模式精准匹配。
  2) 100% 向后兼容 1130all（Calc3/Calc4）、GitHub SpireNet v2.0 / v2.1 / v1.1 权重：
       https://github.com/YuuLuo/spirenet/releases
       （已内置 v0.115.0/v0.114.0 与 v0.113.1 兼容词表）

支持同时放入全部 6 个角色的 .pt 权重，并支持运行时热添加新角色权重：
开局选对应角色与模式时会自动热切换模型并动态协商观测协议（795 / 6939 / 16775963 / 33553179 / 67107611 / 134216475 / 268434203），无需手动改配置或重启服务！
"@
}

$guide = @"
====================================================================
  SpireAdvisor Multiplayer v$ver — 《杀戮尖塔2》($gameVer) 本地 AI 顾问与多人只读建议
====================================================================

本压缩包为【非直播纯净玩家精简版】，不含任何 OBS / 直播导播台组件。
严格遵循公平原则：仅读取玩家屏幕公开信息，不读牌序/随机种子，不改存档与游戏规则。
多人建议默认关闭；开启后也仅在本机为自己的席位提供实验性参考，不参与主机集中推理。

--------------------------------------------------------------------
一、放入模型权重（models/ 目录）
--------------------------------------------------------------------
$modelsSection

--------------------------------------------------------------------
二、快速安装与使用（零 Python 自动引导，开箱即用！）
--------------------------------------------------------------------
方式 A（推荐：全自动随游戏启停，无需手动开黑框）：
  1) 将本包内的整个文件夹：
         mod\SpireAdvisor
     复制到《杀戮尖塔2》游戏目录下的 mods\ 文件夹中，最终路径形如：
         <你的Steam库>\steamapps\common\Slay the Spire 2\mods\SpireAdvisor\SpireAdvisor.dll
  2) 启动游戏，在【设置 → Mods】中勾选启用 SpireAdvisor（首次启用按游戏提示重启一次）。
  3) 在游戏右上角 HUD 面板点击【📂 打开模型目录】（默认位于 %LOCALAPPDATA%\SpireAdvisor\models\），
     将下载好的 .pt 权重文件直接放进去（也可放到 <游戏目录>\mods\SpireAdvisor\models\）。
     放好后无需重启游戏，Mod 会在几秒内自动检测到模型并在后台启动推理服务，关游戏自动退出零残留！

方式 B（可选：手动启动本地推理服务窗口）：
  1) 将下载好的 .pt 权重放入本解压包的 models\ 目录。
  2) Windows 直接双击【启动推理服务.bat】（macOS / Linux 运行 sh server/start_server.sh）。
  3) 看到 listening on tcp://127.0.0.1:47800 即启动成功；进游戏后 Mod 会自动接入外部服务，绝不冲突。

零 Python 自动引导说明：
  * 无需自己提前安装 Python！如果本机已有 64 位 Python 3.10~3.13 会自动创建 ~/.spireadvisor/venv；
    如果本机完全没装 Python（或系统 Python 创建环境失败），会自动从华为云/阿里云镜像或官网下载
    仅约 11 MB 的绿色便携版 Python 3.11 解压到 ~/.spireadvisor/py311（免管理员权限、不改系统 PATH）。
  * 首次运行会自动安装 torch 与 numpy（约 1~3 分钟，支持阿里云/腾讯云/清华国内镜像回退与断点自愈）；
    后续每次启动几秒即连！

--------------------------------------------------------------------
三、快捷键一览
--------------------------------------------------------------------
  F6          开 / 关 画面 Top-K 高亮框（默认开）
  F7          展开 / 收起 详情信息（Δlogit、策略熵、耗时等）
  F8          显示 / 隐藏 HUD 面板
  F9          单步辅助点击（默认关闭，可在 F11 设置菜单中开启；多人模式默认禁用）
  F10         开 / 关 自动爬塔（默认关闭；开启后 AI 按设定节奏自动操作；多人模式默认禁用）
  F11         打开 / 关闭【游戏内设置菜单】（也可直接点击 HUD 右上角 ⚙ 设置 按钮；Esc 关闭）

--------------------------------------------------------------------
四、游戏内设置菜单（F11）与全部时长调节
--------------------------------------------------------------------
在游戏内按 F11 或点击 HUD 顶部【⚙ 设置(F11)】按钮即可打开设置窗口，
支持 4 档一键节奏预设（极速 / 标准 / 舒适观赏 / 慢速解说）、核心开关、
滑块 + [-]/[+] 微调，所有修改【实时生效并自动保存】，支持一键【恢复默认】：
F11 已按【通用】【单人】【多人】分页：实际单人局隐藏多人页，实际多人局隐藏单人页；
未进入对局时两个模式页都可作为配置预览。多人只读建议开关位于【多人】页，默认关闭。

  【功能开关】
   - 自动爬塔 (F10)
   - 画面高亮 (F6)
   - 单步辅助点击 (F9)
   - 结算后自动开新局（默认 AUTO / -1 跟随上局模式、角色与进阶，支持标准与恐惧模式及恐惧轮换角色；可在设置菜单指定重开模式/固定角色/A0~A10；有未完成存档时会优先继续而非放弃）
   - 自动运行时后台保活（切出窗口不降帧、不静音）
   - 自动启停本地服务（含一键打开模型目录 / 重启服务 / 下载权重按钮）

  【全部 12 项时长 / 延迟设置】
   1. 战斗出牌 / 用药间隔         默认  650 ms（范围 50 ~ 15000 ms）
   2. 战斗结束回合延迟             默认  800 ms（范围 50 ~ 15000 ms）
   3. 选牌界面每步延迟             默认  900 ms（范围 50 ~ 15000 ms）
   4. 选地图路线延迟               默认 1500 ms（范围 50 ~ 30000 ms）
   5. 商店/事件/火堆/奖励延迟      默认 1500 ms（范围 50 ~ 30000 ms）
   6. 打开商店货架等待             默认  800 ms（范围 600 ~ 15000 ms）
   7. 自动推进 / 拾金币延迟        默认  500 ms（范围 50 ~ 15000 ms）
   8. 结算界面停留时长             默认 4000 ms（范围 500 ~ 30000 ms）
   9. 主菜单自动开局等待           默认 2500 ms（范围 500 ~ 30000 ms）
  10. 决策画面扫描间隔             默认  100 ms（范围 30 ~ 2000 ms）
  11. 防悬浮窗遮挡延迟 (0=关)      默认 1000 ms（范围 0 ~ 10000 ms）
  12. 防连点冷却时长               默认 3500 ms（范围 500 ~ 15000 ms）

--------------------------------------------------------------------
五、v$ver 多人版主要更新
--------------------------------------------------------------------
  - 首次公开的多人本地只读 AI 建议：每名玩家仅在本机为自己的席位推理。进入联机后按 F11，
    在【多人】页开启「多人只读建议(实验)」（配置项 multiplayer_advisor_enabled，默认关闭）。
  - 本地席位与决策隔离：支持主机、客户端及扩容房间的第 5–8 席；只处理本地玩家的选牌提示、
    奖励、商店、营火、事件、宝箱和战斗。队友仅作为公开信息保留，不作为本地决策目标。
  - 5–8 人扩容房间：全队需使用同一款、同一版本的扩容 Mod（不随本包提供，两款扩容勿叠装）。
    本包不修改大厅上限、联机协议、游戏规则或存档，也不读取牌序、随机种子或未揭示房间。
  - 默认只读保护：多人模式禁用 F9/F10、自动领奖/继续、自动地图/事件/营火和自动重开。
    仅在 F11 显式开启「多人自动操作(测试/高风险)」（multiplayer_autoplay_enabled，默认关闭）
    才允许多人 F9/F10，可能导致不同步或误操作，普通游玩请保持关闭；自动重开仍仅单人可用。
  - 队友出牌后默认重算建议。可在【多人】页关闭重算：仅当本地手牌、能量、生命、药水和合法动作
    等决策条件都未改变时，才跳过推理、保留标为「已过期」的旧建议并清除画面高亮。
  - 多人自动测试可选三种本机出牌节奏：随机抢占 seize（默认）、随机退让 yield、连出让牌 cooldown。
    它们只决定已选好的牌何时点击，不是强同步的回合所有权，不交换回合令牌，也不读取游戏随机数。
  - 联机稳定性与交互修正：火堆选择后可自动继续；购买前校验商店库存，购买任务不再阻塞可能弹出的
    选牌界面；陈旧的选牌提示会自动隔离并在真实界面出现后恢复；AnyPlayer 药水在本地仍是合法目标时
    只对自己提供动作；奖励继续增加宽限，瞬态失败自动退避；模型热切换的等待状态提示更准确。
  - 多人建议基于单人训练权重，属于实验性参考，不重新训练模型；多人模式下的建议准确性未经训练流程验证。

--------------------------------------------------------------------
六、上游基础与发布页
--------------------------------------------------------------------
  - 本版基于上游 YuuLuo/spire-advisor v1.9.0，保留其游戏 v0.115.0 适配、单人全部功能及现有权重兼容性。
  - 本仓库发布与使用说明：https://github.com/hhhjjjcc112/spire-advisor-multiplayer
  - 上游发布记录：https://github.com/YuuLuo/spire-advisor/releases
  - 模型权重：https://github.com/YuuLuo/spirenet/releases
  - 本多人适配不是上游官方合并版本，遵循 MIT License；完整说明与已知限制见包内 README.md。

--------------------------------------------------------------------
七、常见问题
--------------------------------------------------------------------
  Q1: HUD 提示“未找到模型权重”或“未连接推理服务”？
  A1: 请点击 HUD 上的【📂 打开模型目录】确认已放入 .pt 权重文件；首次启动安装 torch/numpy 需 1~3 分钟
      （HUD 会实时显示进度，可点【📄 查看进度日志】查看详情）。若手动运行外部服务，请确认已显示
      listening on tcp://127.0.0.1:47800。

  Q2: 配置文件和日志在哪里？
  A2: 本地安装时配置保存在 <游戏目录>\mods\SpireAdvisor\SpireAdvisor.config.json，
      Steam 创意工坊安装时保存在 %LOCALAPPDATA%\SpireAdvisor\SpireAdvisor.config.json；
      日志保存在 %LOCALAPPDATA%\SpireAdvisor\advisor.log（引导日志为 server_bootstrap.log）。

  Q3: 没有独立显卡（仅 CPU）能运行吗？
  A3: 可以！推理服务默认 -Device auto（有 CUDA/MPS 优先用 GPU，否则自动用 CPU）；
      单帧推理在 CPU 上通常仅需几十毫秒。也可手动传 -Device cpu 启动。

更多模型权重与开源代码：https://github.com/YuuLuo/spirenet
"@
[IO.File]::WriteAllText((Join-Path $pkgDir '使用说明.txt'), ($guide -replace "`r?`n", $crlf) + $crlf, $utf8NoBom)

# Purge any transient/generated artifacts from staging before validation & zipping
Get-ChildItem -LiteralPath $pkgDir -Recurse -Directory -Force -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -ieq '__pycache__' } |
    ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
Get-ChildItem -LiteralPath $pkgDir -Recurse -File -Force -ErrorAction SilentlyContinue |
    Where-Object {
        $_.Extension -in @('.pyc', '.pyo', '.log') -or
        $_.Name -ieq 'SpireAdvisor.config.json'
    } |
    ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }

# Validate all critical bundled files in both mod\SpireAdvisor\ and top-level server\/vocab\
foreach ($relReq in $requiredBundledFiles) {
    $inMod = Join-Path $pkgDir ("mod\SpireAdvisor\" + $relReq)
    if (-not (Test-Path -LiteralPath $inMod)) {
        throw "Staged release ZIP mod payload missing required file: $inMod"
    }
}
foreach ($relTop in @(
    'server\advisor_server.py',
    'server\infer.py',
    'server\mirror_probe.py',
    'server\protocol.py',
    'server\ux_guard.py',
    'server\requirements.txt',
    'server\start_server.ps1',
    'server\start_server.sh',
    'server\spire\structured_obs.py',
    'server\spire\public_inputs_v2.py',
    'server\spire\pubv2_rms.py',
    'server\spire\fool_mech.py',
    'server\spire\crystal_mech.py',
    'server\spire\crystal_mech_v2.py',
    'server\spire\class_deck_mech.py',
    'server\spire\combat_tactical_v2.py',
    'server\spire\pile_forecast_v1.py',
    'server\spire\pile_forecast_v2.py',
    'server\spire\macro_obs_v1.py',
    'server\spire\macro_pubrun_fix_v1.py',
    'server\spire\calc5_inputs.py',
    'server\spire\calc6_inputs.py',
    'server\spire\calc6r6_inputs_v1.py',
    'server\spire\draw_top_select_v1.py',
    'server\spire\dominated_and_power_first_v1.py',
    'server\spire\enchant_select_v1.py',
    'server\spire\orb_control_v1.py',
    'server\spire\fool_control_v1.py',
    'server\spire\defect_detail_v1.py',
    'server\spire\ironclad_control_v1.py',
    'server\spire\ironclad_control_v2.py',
    'server\spire\silent_control_v1.py',
    'server\spire\silent_control_v2.py',
    'server\spire\regent_control_v1.py',
    'server\spire\regent_control_v2.py',
    'server\spire\necro_control_v1.py',
    'server\spire\necro_control_v2.py',
    'vocab\vocab.json',
    'vocab\catalog.json',
    'vocab\removal-ratings.json',
    'vocab\fair-localization-eng.json',
    'vocab\v01131\vocab.json',
    'vocab\v01131\catalog.json',
    'vocab\v01131\removal-ratings.json'
)) {
    $inTop = Join-Path $pkgDir $relTop
    if (-not (Test-Path -LiteralPath $inTop)) {
        throw "Staged release ZIP top-level payload missing required file: $inTop"
    }
}

# 6. Create clean ZIP archive
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $stageRoot,
    $zipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false
)

# Clean staging folder
Remove-Item -LiteralPath $stageRoot -Recurse -Force

$zipInfo = Get-Item -LiteralPath $zipPath
$zipSha = (Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath).Hash.ToLower()
Write-Host ""
Write-Host "============================================================"
Write-Host "Release ZIP ready -> $zipPath"
Write-Host ("  Size   : {0:N0} bytes ({1:N2} MiB)" -f $zipInfo.Length, ($zipInfo.Length / 1MB))
Write-Host "  SHA256 : $zipSha"
$modelsSummary = if ($bundledModels.Count -gt 0) { $bundledModels -join ', ' } else { 'none (weight-free slim release; placeholder added in models\)' }
Write-Host "  Models : $modelsSummary"
Write-Host "============================================================"
