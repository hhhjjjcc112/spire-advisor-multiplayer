# STS2 v0.115.0 多人回归测试

在仓库根目录打开 PowerShell。已准备好本机测试环境时，用一条命令跑四人战斗冒烟测试。

```powershell
& "$HOME\.spireadvisor\venv\Scripts\python.exe" tests\sts2\playtest.py
```

脚本默认启动 4 个离线无头实例，等待每个座位都完成战斗推理、自动点击和下一次决策，打印 `PASS` 后退出。每次运行开头打印 `Logs:` 目录，失败也保留日志。只想检查连接时可用 `--players 2` 减少资源消耗。默认限时 180 秒，从启动推理服务开始计，构建和复制游戏另计。

## 首次准备

- Windows、Steam 版 STS2 beta `v0.115.0`、.NET 9 SDK、支持硬链接的本地临时目录，建议至少 5 GB 空间。脚本检查 `release_info.json`，发现其他版本直接停止。
- 按 [编译引用说明](../../mod/refs/README.md) 准备对应版本的三个 DLL。`SpireAdvisor` 按仓库项目编译，桥和端口插件直接引用游戏原始程序集。
- 使用能运行 [推理服务](../../server/advisor_server.py) 的 Python，实测 3.12。已有 Mod 环境通常在下方的 `$py` 路径。新环境可用 `python -m venv .venv`，设置 `$py = "$PWD\.venv\Scripts\python.exe"`，再运行 `& $py -m pip install -r server\requirements.txt`。模型目录默认为 `%LOCALAPPDATA%\SpireAdvisor\models`，新档至少需要 Ironclad 权重，随机角色建议备齐所有权重。

脚本使用 [sts2-mcp 0.1.0 的 NuGet 包](https://www.nuget.org/packages/sts2-mcp/0.1.0)，仅提取桥接源码。首次下载后可以离线复用，仓库不分发游戏文件、模型、第三方 DLL 或存档。

```powershell
$py = "$HOME\.spireadvisor\venv\Scripts\python.exe"
$tools = Join-Path $env:LOCALAPPDATA 'SpireAdvisor\test-tools'
New-Item -ItemType Directory -Force -Path $tools | Out-Null
$pkg = Join-Path $tools 'sts2-mcp.0.1.0.nupkg'
if (-not (Test-Path -LiteralPath $pkg)) {
    Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/sts2-mcp/0.1.0/sts2-mcp.0.1.0.nupkg' -OutFile $pkg
}
dotnet nuget verify $pkg --all
if ($LASTEXITCODE -ne 0) { throw 'NuGet 签名校验失败' }
& $py tests\sts2\playtest.py --players 2
```

脚本在解包前校验包的 SHA-256 为 `9099f5ba7965e5a3071936dba0bedecbd21a14e95f3f935eafa870f80476874c`。如需自定义路径，可传 `--package <本地 nupkg>`、`--models <权重目录>`、`--game <含 SlayTheSpire2.exe 的目录>`。默认游戏目录是 `C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2`。

## 常用场景

```powershell
# 共享一个推理服务，四个新档，A0 铁甲战士。通过后再留 60 秒给 Agent 查状态
& $py tests\sts2\playtest.py --players 4 --observe 60

# 复制一份已解锁的进度到每个新档，随机选角，每个实例独立推理
# 只有确定哪个进度可用时才传 --progress。这里要求路径唯一
$files = @(Get-Item "$env:APPDATA\SlayTheSpire2\steam\*\modded\profile1\saves\progress.save")
if ($files.Count -ne 1) { throw '请指定唯一的 progress.save' }
& $py tests\sts2\playtest.py --players 2 --per-seat --speed fast --game-port 33811 --progress $files[0].FullName --character RANDOM

# 从战斗检查通过开始，最多再等两小时让主机结算，随后核对各端历史
& $py tests\sts2\playtest.py --finish 7200
```

| 原测试需求 | 外部工具的处理 |
|---|---|
| `-fastmp host_standard`、`-fastmp join` | [playtest.py](playtest.py) 通过 `screen/buttons/press` 操作多人菜单。主机到达选角后才允许客户端加入。 |
| `-clientId`、显示模式 | 脚本为游戏传 `--headless --force-steam=off --clientId=N`。使用 `--gui-host` 时仅主机改为 `--windowed`，离线档使用 1280×720 窗口。游戏用编号隔离离线存档，SpireAdvisor 不再解析启动参数。主机网络 ID 固定为 `1`，与离线档号不同。 |
| `LOBBY_AUTO`、`LOBBY_HOLD_MS` | 所有实例到达选角页后，逐个等待客户端出现 `UnreadyButton`，最后确认主机。`--timeout` 是超时上限，没有固定的开局倒计时。 |
| `CHARACTER`、`INSTANT` | `--character IRONCLAD` 为默认值，另支持已解锁的角色 ID 或 `RANDOM`。按节点属性判断锁定和选中状态。`--speed instant` 为默认值，也可设 `fast` 或 `normal`。仅影响离线档。 |
| 共享或分席推理、端口和线程限制 | 默认共享，`--per-seat` 启动独立服务。脚本从每个服务的 READY 日志读取系统分配的 TCP 端口，为各副本写独立的常规 Mod 配置。子进程的 OMP、MKL、OpenBLAS 和 NumExpr 线程数设为 2。 |
| 游戏端口及并行 | `--game-port` 默认 `33771`。并行时在不同终端指定不同 UDP 端口。每组都使用新的档号和推理端口，多组吞吐量受 CPU 和内存限制。 |
| 槽位日志和 HUD 测试标记 | 终端显示 PID、档号、端口和种子。通过 `SPIRE_ADVISOR_LOG_DIR` 将日志按席位分开，八人局使用 `host` 和 `join1` 至 `join7`。HUD 不显示测试标记。 |

`--players` 取 2–8，超过 4 人需要下面的扩容 Mod。`--observe` 和 `--finish` 二选一。前者保留进程供观察，并检查退出和报错，不能单凭观察时间证明没有卡死。后者等主机写入新 `*.run`，再给客户端最多 60 秒写历史。各端须为同一种子、相同人数、`was_abandoned=false`，并核对角色、座位、进阶、胜负、构建版本、模式、章节和逐层路线。正常战败也算完成，通关另查 `win=true`。比较速度时应控制种子、角色和推理拓扑，分开记录进程耗时与 `run_time`。

### 八人联机测试

先完成上面的首次准备。以下两种方案只选一种。均使用 1 个窗口主机、7 个无头客户端和共享的本地推理服务，每端按自己的真实座位检查战斗。2–4 人未指定 `--lobby-mod` 时保持原版大厅。测试副本会加载扩容 Mod，SpireAdvisor 的发布包不包含它们。

**方案一 · [Unlimited v2.0.2](https://github.com/ajivoin/Sts2Unlimited/releases/tag/v2.0.2)**

5–8 人默认读取下面的 ZIP，也可用 `--lobby-mod <ZIP 路径>` 指定同一版本的文件。脚本校验 SHA-256 后提取清单、DLL、资源包和图标，采用上游默认的 8 人上限。新档使用铁甲战士。

```powershell
$py = "$HOME\.spireadvisor\venv\Scripts\python.exe"
$tools = Join-Path $env:LOCALAPPDATA 'SpireAdvisor\test-tools'
$zip = Join-Path $tools 'v2.0.2-Sts2Unlimited.zip'
if (-not (Test-Path -LiteralPath $zip)) {
    Invoke-WebRequest 'https://github.com/ajivoin/Sts2Unlimited/releases/download/v2.0.2/Sts2Unlimited.zip' -OutFile $zip
}
& $py tests\sts2\playtest.py --players 8 --gui-host --timeout 420 --observe 65
```

**方案二 · [Multiplayer Limit Break 0.3.2](https://github.com/BAKAOLC/STS2-MultiplayerLimitBreak/commit/e27b116a9509b5ca0b846eacf79291e42da78641) 和 [RitsuLib 0.6.23](https://github.com/BAKAOLC/STS2-RitsuLib/releases/tag/v0.6.23)**

把 `--lobby-mod` 和 `--ritsulib` 分别指向可信的独立 Mod 目录。每个目录的根部都要有 `mod_manifest.json` 和同 ID 的 DLL，RitsuLib 需保留配套资源和子目录。脚本会复制整个目录，不能传游戏根目录。实测使用上述提交构建的 DLL、原版清单和工坊 RitsuLib。下面的工坊路径按实际安装目录调整。

```powershell
$py = "$HOME\.spireadvisor\venv\Scripts\python.exe"
$workshop = 'C:\Program Files (x86)\Steam\steamapps\workshop\content\2868840'
$mlb = Join-Path $workshop '3747606832'
$ritsu = Join-Path $workshop '3747602295'
# 若使用本机的独立构建，改为其实际输出目录。例如本次测试使用
# $mlb = Join-Path $env:LOCALAPPDATA 'SpireAdvisor\test-tools\mlb-e27b116-v01150\STS2-MultiplayerLimitBreak'
$files = @(Get-Item "$env:APPDATA\SlayTheSpire2\steam\*\modded\profile1\saves\progress.save")
if ($files.Count -ne 1) { throw '请指定唯一的 progress.save' }
& $py tests\sts2\playtest.py --players 8 --gui-host --lobby-mod $mlb --ritsulib $ritsu `
    --character RANDOM --progress $files[0].FullName --expect-ascension 10 --speed instant `
    --play-pattern seize --no-recompute-after-teammate-card --allow-shared-executor-busy `
    --game-port 33813 --timeout 420 --finish 10800
```

上例要求已解锁随机角色和 A10，原进度偏好为多人进阶 10。若只做短测，把 `--finish 10800` 换成 `--observe 180`。也可移除两个 Mod 目录参数，用方案一的 ZIP 测同一组操作开关。

### 四人 A10 并发出牌测试

先确认源进度已经解锁 A10，且 `preferred_multiplayer_ascension` 为 10。`--expect-ascension` 只校验开局后各端的实际进阶，进阶不符就报错退出。每次重新随机选角和生成种子。

```powershell
$py = "$HOME\.spireadvisor\venv\Scripts\python.exe"
$files = @(Get-Item "$env:APPDATA\SlayTheSpire2\steam\*\modded\profile1\saves\progress.save")
if ($files.Count -ne 1) { throw '请指定唯一的 progress.save' }
& $py tests\sts2\playtest.py --players 4 --gui-host --character RANDOM `
    --progress $files[0].FullName --expect-ascension 10 --speed instant `
    --play-pattern seize --no-recompute-after-teammate-card `
    --allow-shared-executor-busy --timeout 420 --finish 10800
```

四端共用一个后端。三个操作选项对应以下常规配置，只写到各自的测试副本中。

| 脚本选项 | 配置值 | 实际含义 |
|---|---|---|
| `--play-pattern seize` | `multiplayer_play_pattern="seize"` | 随机抢占，不引入退让或连出冷却。也支持 `yield` 和 `cooldown`。 |
| `--no-recompute-after-teammate-card` | `multiplayer_recompute_after_teammate_card=false` | 本地决策条件仍有效时，队友出牌不会单独触发重算。仍然接收队友动作，目标或可选动作变化时可以重算。 |
| `--allow-shared-executor-busy` | `multiplayer_allow_shared_executor_busy=true` | 队友动作正在结算且本地队列为空时，允许提前决策。游戏仍逐个执行动作，目标可能在排队期间失效。 |

当终端打印 `Seed` 后，可在另一个终端运行 `python tests\sts2\watch.py "<本次 Logs 目录>"` 观察。脚本按 `instances.json` 读取所有实例的状态，约每 10 秒向 `progress.jsonl` 写入一条记录。若全组连续 120 秒未观察到楼层、房间、回合、血量或校验序号变化，就提示排查。采样失败也可能触发提示。逐端采样有先后，转场时的短时差异和单端等待需要结合后续记录判断。

## Agent 接入与工具选型

| 项目 | v0.115.0 的证据与取舍 |
|---|---|
| [MrNice/sts2-modding-kit](https://github.com/MrNice/sts2-modding-kit/blob/main/bridge/README.md) | **本仓库选用**。本机用 0.1.0 包内的 Sts2Bridge 编译和实跑，验证了主菜单、选角、准备、速度和局内状态。上游 MCP 的 `launch` 会管理游戏 Mod 和测试档，其包内启动器仍传 `--fastmp=host` / `join`。这里直接使用桥协议，避免接管现有安装或放弃旧局。 |
| [CharTyr/STS2-Agent v0.20.1](https://github.com/CharTyr/STS2-Agent/releases/tag/v0.20.1) | 上游明确适配 public-beta 0.115.0，提供 [HTTP 状态与动作 API](https://github.com/CharTyr/STS2-Agent/blob/v0.20.1/docs/api.md)。适合外部 Agent 接管队友。其[标准队友启动路径](https://github.com/CharTyr/STS2-Agent/blob/v0.20.1/STS2AIAgent/Multiplayer/CoopLaunchPolicy.cs) 仍传 `-fastmp join`。未在本仓库混装实测。 |
| [Gennadiyev/STS2MCP](https://github.com/Gennadiyev/STS2MCP) | 有菜单、多人大厅和整局操作能力。所查 README 标明测试版本为 v0.103.2，未据此认定兼容本机 beta。 |

本机脚本可直接被 Agent 调用。第二个终端使用上一步打印的游戏 PID 查询。`bridge.py` 的命令行只开放查询，避免和局内自动游玩同时操作。

```powershell
$gamePid = 12345  # 换成仍在运行的测试实例 PID
& $py tests\sts2\bridge.py $gamePid look
& $py tests\sts2\bridge.py $gamePid state
& $py tests\sts2\bridge.py $gamePid events
```

若需要 stdio MCP，可以用 `dotnet tool install --tool-path "$tools\mcp" sts2-mcp --version 0.1.0` 安装，将 Agent 的 MCP 命令指向该目录的 `sts2-mcp.exe`，无参数。使用 `instances` 枚举，再用实际数字档号标识每个实例。脚本已经负责启动和清理，勿再调用 `launch`、`start_run`、`stop` 或发出牌指令。此次实测走 [Python 客户端](bridge.py)，未验证特定 Agent 的 MCP 注册和自动选主机行为。

### 隔离边界和防火墙

- [sandbox.py](sandbox.py) 向 `%TEMP%\sts2-lab-*` 复制游戏运行文件，仅在该临时目录内硬链接副本。每份副本有独立配置，开启多人建议和自动游玩，关闭自动重开与托管推理。测试工具与桥均在 `mod/` 外，不进入发布包。
- `--force-steam=off` 使用 `%APPDATA%\SlayTheSpire2\default\1010..1099` 中未占用的档号，避开已有桥命令队列。`--progress` 只复制指定进度，绝不加载原局或复制 `current_run_mp.save`。游戏自身仍可能写用户目录中的普通引擎日志和缓存。
- 原生 ENet 主机和客户端在本机曾分别绑定 `0.0.0.0:33811` 和 `0.0.0.0:57144`。[Windows 防火墙](https://learn.microsoft.com/windows/security/operating-system-security/network-security/windows-firewall/rules) 对新路径的联网程序可能询问是否放行。**本地测试无需允许局域网或公网入站，也不要关闭防火墙。** 现有脚本每次都在测试副本中加载 [TestEnetPort](port_override/Entry.cs)，仅在显式离线、指定测试端口且使用窗口或无头模式时将 ENet 主机和客户端都绑定到 `127.0.0.1`。补丁未加载或 `netstat` 发现非回环 UDP 端点时中止。系统仍可能提示，可取消。
- 推理与桥接 TCP 都使用 `127.0.0.1`。桥从 `%APPDATA%\SlayTheSpire2\bridge\instances\<pid>.json` 读取实际端口和临时令牌，先 `hello` 再发逐行 JSON。不要上传发现文件。上游桥还支持本地文件队列，测试只使用 TCP。不要把桥装进日常游戏。
- 正常返回、超时或 Ctrl+C 时，脚本只结束本次子进程，归档本次新档，并清除对应发现文件和临时副本。强制杀掉启动器或断电可能留下目录或进程。按本次 PID 和可执行路径核对，不要按进程名批量结束游戏。

## 判定与排查

每次查看 `%TEMP%\sts2-results-*` 中本次命令打印的目录。

1. 看 `server.log` 或各席位的 `server.log` 是否有 `READY`。找不到模型时核对 `--models`，找不到 torch 时核对所用 Python。
2. 看各席位的 `game.log`、`initial-config.json` 和 `advisor.log`。卡在选角先查角色是否解锁。进度档可能多出 `StandardButton`，新档可能出现多人提示框，脚本分别处理。
3. `states.json` 是战斗检查后或观察结束时的快照。各客户端的种子、玩家顺序应一致，`me` 与进程对应。每席需有匹配 `mp=True P=N seat=i` 的 `Ask Combat`、后续 `autoplay click: Combat ->` 和下一条决策。仅地图自动推进不计。首次换模型时可能短暂停止，出现 `autoplay resumed after` 后才能通过。
4. `--finish` 的历史归档在各席位的 `profile\modded\profile1\saves\history`。只数 `.run`，忽略 `.run.backup`。诊断卡死时对比全组决策和事件，不以单个席位一段时间无动作作为结论。
5. 结束前，脚本会检查各端 `advisor.log` 中的决策归属以及 `game.log` 中的状态分歧、校验失败。RitsuLib 启动时可能出现 `StateDivergenceMessage` 类型名，单独出现不算同步异常。断线记录及 `[ChecksumTracker] Generating checksum` 的序号与动作仍需另查，对比时忽略括号中的本地对象编号。日志未输出校验值，序号相同不能证明哈希相同。

### 实测记录

Windows 本机 `release_info.json` 显示 `v0.115.0`、提交 `5b7e59a8`。以下两组均使用去掉 FastMP 代码后的 SpireAdvisor、Sts2Bridge 0.1.0 和回环限制，均通过战斗检查。

| 场景 | 实测结果 |
|---|---|
| 4 人，共享后端，Instant，新档 A0 | 种子 `4XRFGUH3VD42`，四个 Ironclad，座位 0–3 均完成战斗点击和后续决策。主机 UDP `127.0.0.1:33771`，三个客户端也为回环。 |
| 2 人，各自推理，Fast，复制进度随机选角 | 种子 `HK3NWJFWQYMH`，A10 Defect 与 Regent，主机 UDP `127.0.0.1:33811`，两个独立推理端口，原进度文件测试前后 SHA-256 一致。 |

### 八人 A10 通关记录

**2026-12-20，游戏 v0.115.0，8 人全部通关。** 使用[八人联机测试](#八人联机测试)方案二。1 个窗口主机和 7 个无头客户端共用一个本地推理服务，全部使用独立离线档。8 端读回的速度均为 `instant`。随机选角，出牌规律 `seize`，关闭“队友出牌后重算建议”，开启“不等待队友动作结算”。仅在本地输入及合法动作仍有效时跳过重算，游戏按原规则依次结算。全程没有人工接管。

8 份 `1797703484.run` 均为标准模式、种子 `MZ5QNMESF9KU`、进阶 10、`win=true`、`was_abandoned=false`。三幕分别经过 16、15、15 层，第 45 层击败 Aeonglass，第 46 层击败 Queen。主机局内用时 5,009 秒（1 小时 23 分 29 秒），`join2`、`join3` 和 `join4` 多记 1 秒。除用时及各端本地保存的 `event_choices.variables` 外，历史逐字段一致。原进度档 SHA-256 在测试前后一致。

| 实例 | 随机角色 | 决策记录 | 自动点击 | 跳过队友出牌重算 | 末层历史血量 |
|---|---|---:|---:|---:|---:|
| host | FOOL | 1,406 | 911 | 1,730 | 54/77 |
| join1 | IRONCLAD | 1,322 | 844 | 1,677 | 55/80 |
| join2 | SILENT | 1,970 | 997 | 1,494 | 82/82 |
| join3 | NECROBINDER | 1,356 | 735 | 1,439 | 66/66 |
| join4 | NECROBINDER | 1,157 | 801 | 1,673 | 81/81 |
| join5 | REGENT | 1,403 | 919 | 1,708 | 35/75 |
| join6 | SILENT | 1,219 | 778 | 1,520 | 66/75 |
| join7 | REGENT | 1,787 | 936 | 1,531 | 45/75 |
| 合计 | | 11,620 | 6,921 | 12,772 | |

- 8 端均有对应真实席位 0–7 的战斗建议、点击和后续决策。战斗中返回原建议的 `Ask Combat ... peek=True` 共 197 次。目标标为第 5–8 位队友的自动点击共 69 次。自动点击数包含重试。
- `watch.py` 完成 476 次全员采样，最长连续未观察到进展为 21 秒。逐端查询存在时间差，曾有一次楼层和房间不同、四次回合不同。8 端各连续记录 4,358 条校验动作（0–4357），忽略本地对象编号后逐条一致。未发现游戏报告的状态分歧、校验失败或中途掉线。
- Advisor 和推理服务均无 `ERROR`。14 次无可用界面的选牌提示被自动隔离，`join3` 的一次奖励页继续操作重试后恢复。
- 8 端都记录了同一次 `COLLISION_COURSE` 取消。动作 3121 在结算时缺少目标 8（校验序号 2170），`join7` 随后把这张牌打向目标 10（序号 2178）。该端另有 5 条商店动画 `NMerchantCard.DoRelicFlash` 空引用日志。游戏还记录了词表清单解析和渲染等错误，均未阻止结算。仅凭本局无法确定这些异常与扩容或并发开关的因果关系。

#### Unlimited 八人短测

方案一的 Unlimited v2.0.2 在新档 A0 用 8 名铁甲战士完成了首战和奖励，进入第 2 层，种子 `YV1YENJ8YQRV`。8 端共记录 383 条决策、58 次自动出牌。Unlimited 启动时报告 3 个泛型或抽象类型的补丁警告。该方案仅做短测，未验证整局。以上均为本机回环测试。

### 四人 A10 通关记录

**2026-12-20，本机 v0.115.0，四端均通关。** 按[四人 A10 并发出牌测试](#四人-a10-并发出牌测试)运行一局，全程无需人工接管。未观察到卡死、掉线或持续的状态分歧。种子 `74Y6ETBPQFQ8`，标准模式，三幕分别经过 16、15、15 层，第 46 层击败 `ENCOUNTER.TEST_SUBJECT_BOSS`。四份 `1797700748.run` 均为 `ascension=10`、`win=true`、`was_abandoned=false`、`run_time=1551` 秒（25 分 51 秒）。

主机开窗口，三个客户端无头。四端均由桥读回 `instant`，共享 `127.0.0.1:13791` 上的一个推理服务，游戏使用本机回环。四份配置均为随机抢占、不因队友出牌单独重算、允许队友动作结算中决策。端口由系统分配，复测时无需固定。原进度文件测试前后的 SHA-256 一致。

| 席位 | 随机角色 | 决策记录 | 自动点击 | 跳过队友出牌重算 | 末层历史血量 |
|---|---|---:|---:|---:|---:|
| host | NECROBINDER | 1,093 | 906 | 742 | 33/72 |
| join1 | NECROBINDER | 1,415 | 1,130 | 875 | 35/72 |
| join2 | DEFECT | 1,223 | 963 | 689 | 25/88 |
| join3 | FOOL | 1,381 | 956 | 659 | 87/113 |
| 合计 | | 5,112 | 3,955 | 2,965 | |

**进度和同步**

- 合并四份 `advisor.log` 的 `decision #` 时间戳，相邻两次决策最长间隔 26.672 秒，之后自行恢复。决策含自动动作，点击数包含重试。四份 Advisor 日志和推理服务均无 `ERROR`。
- 从第 13 层开始，`watch.py` 在 01:22:31 至 01:45:03（UTC+8）采样 135 次，均成功读取四端。未触发 120 秒无进展告警。每次采样的种子、幕、层、房间均一致。第 13、26 层各一次回合读数有差异，下一次采样均对齐。第 45 层曾有一端落后 5 个校验序号，约 10 秒后追上。
- 完整游戏日志中，各端均连续生成 3,024 条校验记录（0–3023），去掉本地对象编号后对应动作逐条一致。未发现游戏报告的状态分歧或校验失败。
- 四份结算的玩家数据、路线和战斗结果一致。逐字段比较只有第 3、4、19、36 层的 `event_choices.variables` 存放位置不同，每份历史只在本地玩家名下写入，按层比较变量值一致。复查时可按字段比较，直接比较整个文件的哈希会报差异。

**需要留意的异常**

- 四端都记录了同一次 `SEVERANCE` 取消（动作 282，校验序号 205）。前一张 `UNLEASH` 也指向目标 4，轮到 `SEVERANCE` 时游戏提示缺少目标，随后继续执行动作。这个样本不足以确定取消是否由并发出牌设置引起。
- `join3` 在奖励页遇到 3 次没有对应界面的 `Discovery` 选牌提示，约 3 秒后自动隔离并继续。最后一次采样时主机与 `join1` 已进入结算，另两端仍在事件页，血量显示也随界面不同。`join2` 和 `join3` 各重试一次 `Continue`，均在主机写入历史后约 5 秒内完成结算。
- 游戏还记录了词表 JSON 被当成 Mod 清单解析、无头渲染和终局 `Godot.GpuParticles2D` 对象已释放等错误。四端均成功保存历史。词表元数据为 v0.114.0，按兼容模式加载。这一局只覆盖本地回环、一个随机种子和上述四个席位，未覆盖公网延迟、多组并行或全部新内容。

### 离线回归检查

无需启动游戏的回归检查可在仓库根目录运行。

```powershell
python -m unittest discover -s tests/sts2 -v
dotnet run --project mod/tests/PlayPolicyTests -c Release
dotnet run --project mod/tests/FreshnessSettingsTests -c Release
```
