# SpireAdvisor Multiplayer

基于 [YuuLuo/spire-advisor](https://github.com/YuuLuo/spire-advisor) `v1.9.0` 的《杀戮尖塔2》（Slay the Spire 2）多人模式本地只读 AI 建议适配版本。

> **原项目**：SpireAdvisor — Slay the Spire 2 AI Advisor & Auto-Play Mod（MIT License）
>
> **本仓库**：`hhhjjjcc112/spire-advisor-multiplayer`，版本 `1.9.1`
>
> **适用游戏版本**：Slay the Spire 2 `v0.115.0`

---

## 简介

本版本在保留原项目单机全部功能的基础上，为《杀戮尖塔2》多人合作模式增加了**每名玩家本地推理、只读展示**的 AI 决策建议。

- **每名玩家本地预测**：每个客户端独立运行本地 Python 推理服务，只分析和建议自己控制的席位；主机不承担其他玩家的推理。
- **默认关闭的实验功能**：配置项 `multiplayer_advisor_enabled` 默认 `false`，可在游戏内 `F11` 设置中实时开启。
- **单机行为不变**：单人模式下扫描、观测编码、`F9` / `F10` 行为保持上游 `v1.9.0` 逻辑。
- **多人默认只读**：多人模式中默认禁用 `F9` 单步辅助点击、`F10` 自动爬塔、自动领奖、自动结束回合和自动重开。
- **高风险测试开关**：`multiplayer_autoplay_enabled`（默认 `false`）用于自动化测试；对局中开启后会立即启用本机自动操作（可在设置中或用 `F10` 暂停/继续），并允许多人的 `F9` / `F10`，可能导致不同步或误操作，普通游玩请保持关闭。
- **公平视角**：只读取公开可见状态，不读取抽牌顺序、RNG 种子或未揭示房间，不修改游戏规则或存档。

> 现有 SpireNet 权重是在单人数据上训练的，本适配不会重新训练模型。多人模式下的建议属于**实验性参考**，请不要完全依赖模型输出。

---

## 多人模式特性

### 1. 本地席位识别

通过 `LocalContext.GetMe` / `LocalContext.NetId` 识别本客户端控制的玩家席位：

- 不再假设本地玩家一定是 `Players[0]`；
- 支持主机与非主机玩家；
- 在席位尚未绑定或观战状态下等待识别，不发送决策请求。

#### 5–8 人扩容联机

同一房间的玩家请选用同一款、同一版本的扩容 Mod，按它的说明安装前置并设置房间人数。已在游戏 `v0.115.0` 分别用 [Unlimited: No Player Limit v2.0.2](https://github.com/ajivoin/Sts2Unlimited/releases/tag/v2.0.2) 和 [Multiplayer Limit Break 0.3.2](https://github.com/BAKAOLC/STS2-MultiplayerLimitBreak/commit/e27b116a9509b5ca0b846eacf79291e42da78641)（配 [RitsuLib 0.6.23](https://github.com/BAKAOLC/STS2-RitsuLib/releases/tag/v0.6.23)）实测 8 人联机。两款扩容 Mod 请勿叠装。

SpireAdvisor 不修改大厅上限、联机协议或难度。进入扩容房后，在 `F11` 开启多人建议即可。席位按实际队伍名单和网络 ID 匹配，第 5–8 位也能读取本人的手牌可用性和战后奖励。切回之前的决策时仍只向模型发送本地单席位观测。多人自动操作保持默认关闭。

### 2. 本地决策隔离

多人模式中只处理本地玩家的内容：

- 选牌提示（`SelectionCapture` 只返回本地玩家的 prompt）
- 战后奖励、卡牌奖励
- 商店
- 营火
- 事件
- 宝箱
- 战斗手牌、能量、药水和目标

队友的选牌、奖励和操作不会进入本地建议；`InputLog` 只记录本地玩家的动作。

### 3. 单席位观测投影

多人决策默认使用 `SoloPlayer` 单席位投影：

- 本地玩家映射为模型视角的 seat 0；
- `N_SEATS = 1`，`ViewMode = 0`；
- 队友仍作为公开 ally 行保留，用于实体索引对齐和合法目标描述；
- 不把队友的牌组和遗物混入本地玩家的 `CARDS` / `RELICS` 主输入；
- 屏蔽跨席位地图、事件、宝箱投票位，避免污染单人模型输入。

这样可以让现有单人训练权重处在更接近训练分布的输入上。

### 4. 联机状态同步与等待

- 默认在公开状态变化导致投影帧内容变化时自动重新推理；多人设置中可关闭“队友出牌后重算建议”（`multiplayer_recompute_after_teammate_card`），详见下文；
- 只检查本地席位的 ActionQueue，不被队友排队动作阻塞；
- 本地玩家结束回合、阵亡、已投票或已选择营火后，HUD 显示等待状态并清空旧建议；
- 每个玩家使用独立的服务端 `game` key，隔离 `UXGuard` / `CycleBan` 等推理状态；
- 过期请求的回复会被丢弃，避免旧建议重新渲染。

“队友出牌后重算建议”默认开启，保持上述行为。关闭后，只读取本机已经同步的公开动作队列与出牌完成信号：只有确认是队友打出的牌、本机正在等待自己的决策、且本地手牌/能量/生命/药水/可选动作等决策相关信息均未改变时，才跳过推理并保留上一次建议。跳过时推进观察进度，但不推进提问步号，也不新增推理请求；整个出牌结算过程不会逐帧反复重算。

保留的建议会明确标为**已过期**并清除画面高亮。因为只有本地手牌、能量、生命、合法目标和动作顺序等均未改变时才会跳过，这份缓存仍对应同一组合法本地动作，F9 / 多人测试自动操作可以继续执行它（尚无已返回的回复时则继续等待）。自己的操作、本地状态或合法目标变化、归属不明、牌被取消或一帧内混有其他动作时仍会正常重算；重新打开开关会立即补算一次。为减少重算，关闭后队友只改变敌人血量、格挡、状态或意图时可能继续使用此前建议，请按需要开启重算。开关、判断和过期缓存都只在本机，不增加网络包、服务端字段或跨客户端同步。

### 5. 只读保护与多人自动化测试开关

多人模式下默认强制禁用以下操作，且无法通过快捷键或设置重新开启：

- `F9` 单步辅助点击
- `F10` 自动爬塔
- 自动领奖 / 自动继续
- 自动地图、事件、营火操作
- 自动重开

`F6` 高亮、`F7` 详情、`F8` HUD、`F11` 设置仍可正常使用；顶栏实时胜率也会在启用多人建议后显示。

如需在多人模式中做自动化测试，可在配置文件或 `F11` 中开启 **多人自动操作(测试/高风险)** / `multiplayer_autoplay_enabled`：

- 在对局中（或开局前的设置预览中）开启该开关时，会**立即启用本机运行时自动操作**，不需要再额外按一次 `F10`；设置页“多人”页会展开“本机自动操作 (F10)”开关，可随时暂停/继续，`F10` 也可以直接切换；
- 开启权限后，多人局中允许 `F9` 辅助点击（还需在单人页开启 `assist_click_enabled`）与 `F10` 自动执行当前本地席位的建议动作；
- 关闭该高风险开关会同时停用本机自动操作；处于多人对局但未开启该开关时，运行时自动操作会被强制关闭且无法通过设置或快捷键打开；
- 自动重开仍只在单人模式生效，不会从多人局自动创建单人局；
- 联机同步与动作竞争由游戏本身处理，Mod 不提供跨玩家排序；不同步、误点、清空存档等风险由测试者自行承担。

### 6. 多人行为修正

- **火堆行动后自动继续**：本地玩家在多人火堆完成休息/锻造/锻炼后，不再卡在 `rest done` 等待态；仍会显示离开火堆操作，待界面允许后自动继续。
- **商店购买更稳**：购买前等待本地商店库存真正打开、刷新遗物闪光并校验当前库存条目仍有效；发出购买后立即返回 AutoPlay 循环，不阻塞购买任务（购买遗物/卡牌移除可能立刻弹出选牌界面，阻塞会导致死锁），失败仅在后台日志记录；库存不可用等可恢复情况仍按正常节奏重试。
- **药水目标安全**：多人单机权重适配中，`AnyPlayer` 药水在本地玩家仍为合法目标时只对自己提供使用动作，避免濒死时把防御/恢复药水误指向队友；只有本地玩家不可作为目标时才保留队友目标。HUD 也会明确显示 `-> 队友 角色 (NP)`。
- **模型切换提示修正**：进入新角色对局时，在服务端尚未完成首次自动切换前显示“正在自动切换模型”，不再误报“模型目录未找到对应权重”；若服务端返回切换失败，会显示具体错误。

### 7. 多人出牌规律（纯本机节奏，不共享状态）

开启多人自动操作后，可在 `F11` 的“多人出牌规律”中选择本机自动战斗出牌的节奏。规则只决定**已经由模型选好的战斗卡牌**何时点击，不改变选牌或目标；F9 单步、手动点击、药水、结束回合和战斗外操作不受限制。每个客户端只使用本机计时器、本机随机数和已同步到本机的动作归属，不交换回合令牌或共享窗口计数，也不读取或推进游戏 RNG。

- **随机抢占（`seize`，默认）**：保持原行为，正常出牌延迟结束就点击，由主机收到动作的先后决定。
- **随机退让（`yield`）**：每张待出的牌独立按概率退让（默认 35%），在正常延迟之外再随机等待 200ms 到配置上限（默认 1500ms）。等待时看到任意玩家行动就取消本次等待、等下一机会重新判断；只有其他可行动队友存在时才退让，所有自动客户端都退让时最先结束随机等待者继续出牌。等待不计为点击失败，不会触发自动操作退避或熔断。
- **连出让牌（`cooldown`）**：如果紧邻的上一个玩家动作是自己自动打出的牌，且仍有其他可行动队友，就在这张牌结算后的下一个空闲机会先给队友留出优先窗口（默认 1200ms，从自己上一张牌结算、本机执行器重新空闲时计时，原有正常出牌延迟计入）。队友在窗口内出牌就取消等待，窗口到期仍无人出牌则自己继续；每次连续出牌都会重新留窗口，避免同一客户端一直连出。上一张是队友出的、期间夹有队友出牌/用药/结束回合等动作、只剩自己或归属未知时直接按抢占处理；这个窗口只给一次，不会被之后无关的忙碌或下一回合重新续上。

这些规律是**本机让牌**，不是强同步的回合所有权：人类或未装 Mod 的队友可以随时抢先，队友是否安装同版本 Mod、是否也开启自动操作都不可知；不同客户端选了不同规律时仍能继续游戏，只是不会形成整齐的轮流效果。HUD 顶栏在联机自动操作时会显示当前规律以及“退让中 / 让队友先出”的本地等待状态。空值或未知规律名回退到 `seize`。

另有一个默认关闭的实验项 `multiplayer_allow_shared_executor_busy`（“不等待队友动作结算”）。默认情况下，队友卡牌正在执行时 Mod 会等共享执行器空闲后再枚举本地决策；实验项开启后，仅当正在执行的动作能明确归属于其他玩家且本地动作队列为空时，才允许继续生成本地建议和尝试自动点击。它不会改变游戏逐张结算的规则，也不会让多张牌同时生效；可能读取到动画/结算中的临时状态，游戏也可能暂时拒绝输入，因此应与稳定性确认分开使用。

### 8. 本地多人回归测试

开发者可按[多人测试手册](tests/sts2/README.md)在 Windows 上启动 2–8 个离线实例，默认 4 人全无头。5–8 人需准备扩容 Mod，见[八人联机测试](tests/sts2/README.md#八人联机测试)。`--gui-host` 仅显示主机窗口。脚本通过 Sts2Bridge 操作主菜单、开房、加入和准备，入局后交给 SpireAdvisor。测试使用临时游戏副本、独立离线档和本机回环连接。

发布版已移除 FastMP 测试入口。旧手册里的 `-fastmp`、`-clientId` 仍可能被游戏自身读取，SpireAdvisor 不再根据它们改变推理端口、日志、选角或动画速度。`SPIRE_ADVISOR_FASTMP_*` 开关已停用。普通玩家无需安装桥接工具或测试插件。

### 9. 通用稳定性改进

- **Reward Proceed 宽容等待**：点击「继续」时若按钮因合作同步尚未可点击，会等待约 2.5 秒的界面切换宽限，不再立即判失败。
- **联机陈旧选牌提示自愈**：战斗结束可能取消由 `Tools of the Trade` 等能力触发的选牌 hook，留下一个永远不完成、也没有对应界面的选牌任务。现在会先等待真实选择界面约 3 秒；仍无界面则隔离该提示并继续处理奖励、地图等决策，若真实界面稍后才出现仍会恢复正常选牌，不再让整队永久等待。
- **瞬态失败退避与可恢复熔断**：UI 暂不可点等瞬态失败按 350ms → 700ms → 1.4s → 2.8s → 4s 退避，不计入硬失败熔断；只有在 1 秒内连续 5 次硬失败才暂停动作 1.5 秒，界面变化或冷却结束会自动恢复，不再关闭 Auto-Play。
- **探测稳健性**：端口 hello 探测超时提升到 2.5 秒并重试；服务端 `hello` 不再争用推理锁。已附着外部服务时，单次探测失败不会立即切端口另起服务，需连续探测失败或客户端实际断连才切换，避免正常场景误起第二个推理服务。

---

## 安装

### 方式一：直接使用打包结果

1. 退出游戏。
2. 将 `dist\SpireAdvisor` 整个目录复制到游戏目录：

   ```text
   <Slay the Spire 2>/mods/SpireAdvisor/
   ```

   目录中应包含：

   ```text
   SpireAdvisor.dll
   SpireAdvisor.json
   server/
   vocab/
   ```

3. 启动游戏，在 **设置 → Mods** 中确认启用 `SpireAdvisor`（首次启用可能提示重启一次）。
4. 下载模型权重 `.pt` 文件，放入：

   ```text
   %LOCALAPPDATA%\SpireAdvisor\models\
   ```

   权重来源：[SpireNet Releases](https://github.com/YuuLuo/spirenet/releases)。每个角色/模式一个 `.pt` 文件，支持全部 6 个角色，放置后会自动扫描并热切换。

### 方式二：从源码构建并安装

环境要求：

- Windows + .NET 9 SDK
- 游戏内 Python 推理依赖由 Mod 首次启动自动准备
- 编译需要 `mod/refs/` 下的游戏引用 DLL，详见 [mod/refs/README.md](mod/refs/README.md)

构建打包（不修改游戏目录）：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build_mod.ps1
```

构建并安装到游戏目录：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build_mod.ps1 -Install
```

安装脚本会保留已有的 `SpireAdvisor.config.json` 和 `models/`。

---

## 使用说明

### 启用多人建议

1. 进入游戏，按 `F11` 打开设置。
2. 开启 **多人只读建议(实验)** / **Co-op Advice (Exp.)**。
3. 在“多人”页选择是否开启 **队友出牌后重算建议**；默认开启。
4. 如需多人自动化测试，再开启 **多人自动操作(测试/高风险)** / `multiplayer_autoplay_enabled`：对局中开启会立即开始本机自动操作，同时展开本机自动操作开关、出牌规律和测试用时长。
5. 也可以在配置文件中设置：

   ```json
   "multiplayer_advisor_enabled": true,
   "multiplayer_recompute_after_teammate_card": false,
   "multiplayer_autoplay_enabled": true
   ```

开关支持在多人对局中实时切换，无需重启游戏。自动化测试开关风险较高，请在测试配置中使用。

`F11` 设置按用途分为三个页面：**通用**放置界面、模型、高亮、顶栏胜率、本地服务和扫描间隔；**单人**放置 F9 单步辅助、自动操作、自动开新局及其目标与时长；**多人**放置只读建议、是否在队友出牌后重算、默认关闭的“不等待队友动作结算”实验项，以及需显式开启才展开的多人测试自动操作、本机自动操作开关和让牌规律。实际单人局中不显示多人页，实际多人局中不显示单人页；未进入对局时两个模式页都作为“配置预览”提供，方便开局前设置，进入对局后自动锁定到真实模式。切换页面或隐藏开关只改变显示，不清除已保存的值。

### 运行逻辑

```text
每个玩家本地客户端
  └─ Scanner：只处理本地玩家席位
       └─ ObsEncoder：SoloPlayer 单席位投影
            └─ 本地 Python 推理服务（127.0.0.1）
                 └─ HUD / 高亮 / 胜率
```

- 每名玩家各自启动本地推理服务，互相独立；
- 不增加主机集中推理、跨客户端 RPC 或队友观测上传；
- 游戏同步与规则仍由原版多人主机逻辑负责；
- 每名玩家可以为自己的角色独立选择权重和配置。

### 快捷键

| 按键 | 作用 |
|---|---|
| `F6` | 开关画面 Top-K 高亮 |
| `F7` | 展开/收起 HUD 详情 |
| `F8` | 显示/隐藏 HUD |
| `F9` | 单步辅助点击（多人需开启 `multiplayer_autoplay_enabled`） |
| `F10` | 开关自动操作（多人需开启 `multiplayer_autoplay_enabled`） |
| `F11` | 打开/关闭设置面板 |

---

## 配置说明

配置文件位置：

- 本地 `mods/SpireAdvisor/` 安装：

  ```text
  <Slay the Spire 2>\mods\SpireAdvisor\SpireAdvisor.config.json
  ```

- Steam Workshop 安装：

  ```text
  %LOCALAPPDATA%\SpireAdvisor\SpireAdvisor.config.json
  ```

常用字段：

| 字段 | 默认值 | 说明 |
|---|---|---|
| `multiplayer_advisor_enabled` | `false` | 多人只读建议实验开关 |
| `multiplayer_recompute_after_teammate_card` | `true` | 队友出牌后是否重算；关闭时保留旧建议并标为过期，只跳过确认不影响本地决策的队友出牌 |
| `multiplayer_allow_shared_executor_busy` | `false` | 实验项：允许在已识别为其他玩家的动作执行期间枚举本地决策；不改变游戏逐张结算规则 |
| `multiplayer_autoplay_enabled` | `false` | 高风险测试开关：对局中开启会立即启用本机运行时自动操作，并允许多人 `F9`/`F10`；关闭会停用本机自动操作 |
| `multiplayer_play_pattern` | `"seize"` | 多人自动出牌节奏：`"seize"` 随机抢占 / `"yield"` 随机退让 / `"cooldown"` 连出让牌 |
| `multiplayer_yield_chance_percent` | `35` | 随机退让概率，0–100 |
| `multiplayer_yield_max_delay_ms` | `1500` | 随机退让在正常出牌延迟之外的最大等待，300–5000ms |
| `multiplayer_own_cooldown_ms` | `1200` | 连出让牌给队友的优先窗口，0–5000ms；0 为关闭 |
| `server_host` / `server_port` | `127.0.0.1` / `47800` | 本地推理服务地址 |
| `auto_manage_server` | `true` | 自动启停本地 Python 推理服务 |
| `models_dir` | `""` | 自定义模型目录，留空使用默认目录 |
| `selected_model` | `"auto"` | 自动按本地角色选模，或手动固定 `.pt` |
| `language` | `"auto"` | 跟随游戏 / `zh` / `en` |
| `scan_interval_ms` | `100` | 决策扫描间隔（毫秒） |
| `top_n` / `top_p` | `8` / `1.0` | HUD 最多动作数 / 累计概率过滤 |
| `highlight_enabled` / `highlight_top_k` | `true` / `3` | 画面高亮开关与数量 |
| `assist_click_enabled` | `false` | F9 辅助点击开关 |
| `autoplay_enabled` | `false` | F10 自动操作开关 |
| `autoplay_auto_restart` | `false` | 单人对局结束后自动重开 |
| `log_decisions` / `dump_frames` | `false` / `false` | 调试日志 / 原始观测帧转储 |

其余计时、速度模板、HUD 缩放等设置可在 `F11` 中直接调整并自动保存。

---

## 已知限制

- 现有 `.pt` 权重未在多人模式数据上训练，多人建议的准确性未经训练流程验证。
- 已实测上述两款扩容 Mod 的 8 人本地回环联机。未验证其他扩容实现、超过 8 人的房间或公网延迟下的表现。
- 多人模式默认不提供 F9 辅助点击和 F10 自动操作；仅当显式开启 `multiplayer_autoplay_enabled` 时用于自动化测试，不提供单人复盘接管。
- 队友的部分主机私有状态（例如完整的每人投票账本、就绪位等）客户端无法精确读取，会按未知/中性值处理。
- 某些多人专属卡牌、遗物或 Mod 角色没有对应的 SpireNet 训练数据，模型可能只能看到 `[UNK]` 或给出有限质量的建议。

---

## 自动化测试

```powershell
# 编译 Mod
dotnet build mod\SpireAdvisor.csproj -c Release -nodeReuse:false -p:UseSharedCompilation=false

# 服务器协议与推理回归
python -B server\tests\test_server.py

# v1.9.0 相关回归
python -B server\tests\test_v190_fixes.py

# 多人本机出牌节奏策略与配置回归（无第三方依赖）
dotnet run --project mod\tests\PlayPolicyTests\PlayPolicyTests.csproj -c Release -nodeReuse:false -p:UseSharedCompilation=false
```

> 服务器测试需要安装 `torch` 与 `numpy`；也可以使用管理脚本自动创建的 `~/.spireadvisor/venv` 环境。

已通过的本地验证：

- `dotnet build`：0 warnings / 0 errors
- `server/tests/test_server.py`：43 项通过
- `server/tests/test_v190_fixes.py`：9 项通过
- 游戏启动冒烟测试：Mod 正常初始化、本地推理服务进入 READY、编码器启动无异常
- [8 人联机测试](tests/sts2/README.md#八人-a10-通关记录)覆盖 1 个窗口主机和 7 个无头客户端。Multiplayer Limit Break 完成 A10 随机角色整局并通关，Unlimited 完成 A0 首战及奖励流程。

完整 2P/3P/4P 联机行为仍需在真实联机对局中按测试矩阵验证。

---

## 仓库结构

```text
spire-advisor-multiplayer/
├── mod/
│   ├── src/                  # C# Mod 源码（配置、扫描、Advisor、AutoPlay、HUD）
│   ├── Shim/                 # 运行上下文等编译垫片
│   ├── HostSrc/              # 公开观测编码器（含 SoloPlayer 多人投影）
│   ├── refs/                 # 编译期游戏引用 DLL（gitignored）
│   └── SpireAdvisor.json     # Mod 清单
├── server/                   # 本地 Python 推理服务与测试
├── vocab/                    # 观测词表、目录与本地化表
├── models/                   # 模型权重放置目录（*.pt gitignored）
├── scripts/                  # 构建、打包、安装脚本
└── dist/                     # 构建产物（gitignored）
```

---

## 致谢与来源

- 上游项目：[YuuLuo/spire-advisor](https://github.com/YuuLuo/spire-advisor) `v1.9.0`
- 模型与训练项目：[YuuLuo/spirenet](https://github.com/YuuLuo/spirenet)
- 多人本地席位与投影设计参考了上游相关讨论与实现，包括：
  - [YuuLuo/spire-advisor PR #9](https://github.com/YuuLuo/spire-advisor/pull/9) 的 `ObsEncoder.SoloPlayer` 单席位投影思路
  - [HorizonExploration/spire-advisor-multiple](https://github.com/HorizonExploration/spire-advisor-multiple) 的实验性开关与只读防护
  - [azemu12/spire-advisor](https://github.com/azemu12/spire-advisor) 的 `LocalSeat` 与本地 prompt 过滤思路

本次多人适配并非上游官方合并版本；相关实现遵循 MIT License。

## License

[MIT](LICENSE)
