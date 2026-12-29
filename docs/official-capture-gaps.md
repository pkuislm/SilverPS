# 官服抓包补齐数据清单与协议触发机制 (Official Capture Gaps)

本文档汇总 `SilverPS`（`SPServer`）当前版本中**客户端资源已剥离、表内为空、或仅由服务端下发**的全部数据项，并说明每张表/数据的**精确下发协议（`CS_* → SC_*` 与主动推送 `SC_*_NTF`）**、**客户端触发时机与 Lua 源码出处**、当前恢复进度与增量合并 SOP。

> 说明：所有统计基于当前资源快照 `Resources/Tables.bin`、`Resources/BattleMonsters.json`、`config/*.json` 及反编译客户端 Lua（`Resources/DecompiledScriptByteCode`）核对得出。**禁止**手动修改 `Resources/Tables.bin`、`Resources/Tables.json` 或 `Resources/Snapshot.json`。

---

## 1. 总览

| 模块 / 配置表 | 下发协议 (`CS → SC` / 推送 `NTF`) | 客户端触发时机 | 客户端资源状态 | 当前恢复进度 | 兜底策略 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **服务端怪物战斗属性**<br>（对应 `BattleMonsters.json` 128 个 `AttrId`） | `20908 CS_GET_BATTLE_DATA_REQ` → `20909 SC_GET_BATTLE_DATA_RSP`<br>（配套 `20910/20911` 清理、`20912/20913` 全量查询） | **按需自动触发**：战场资产预加载时按每批 ≤20 个 `attr_ids` 发送（非登录全量） | 仅保留 305 行通用/角色属性 `S_BattleAttributeTable`；怪物 `FightAttributeID` 行服务端加密下发 | **67 / 128** 个 `AttrId`（精确解密） | 5 类原型拟合 + 等级曲线 (`BattleMonsters.json`) |
| **`P_FunctionalNPC_Com`**<br>通用功能 NPC 坐标 | `24460 CS_NPC_POS_REQ` → `24461 SC_NPC_POS_RES`<br>`24462 CS_NPC_POS_BY_ID_REQ` → `24463 SC_NPC_POS_BY_ID_RES` | **进图加载 + 打开大地图**自动批量拉取 `24460`；**追踪空坐标 NPC** 时单点触发 `24462` | `Position` / `Rotation` 列 **0/985**（已剥离） | **985 / 985 (100%)** | — |
| **`P_FunctionalNPC_Com_QD`**<br>支线功能 NPC 坐标 | 同上（`24460/24461`、`24462/24463`） | 同上 | 坐标字段已剥离 | **22 / 22 (100%)** | — |
| **`P_PatrolMonsterClusterTable`**<br>巡逻怪簇坐标 | 坐标：`21503 CS_PATROL_MONSTER_POS_REQ` → `21504 SC_PATROL_MONSTER_POS_RES`<br>冷却：`21500/21501` + 推送 `21502` | **进入大世界网络初始化**自动全量拉取所有 `BlockID` 的坐标与冷却 | `Position` / `Rotation` 列 **0/313**（已剥离） | **313 / 313 (100%)** | — |
| **`Expose`**<br>揭发怪组、行人线与区域计数 | 怪组：`20008 CS_EXPOSE_GET_MONSTER_LIST` → `20009`<br>行人线：`20019 → 20020` + 推送 `20021/20022`<br>区域计数：`20023 → 20024` + 推送 `20025/20026` | `20008`：**角色移动进入 400m 范围**或时间/天气变化自动触发<br>`20019/20023`：**进入大世界初始化**自动拉取，跨天/变更推送 | 服务端表 `P_ExposeMonster.xlsx` 不在客户端；限流表在客户端但计数在服务端 | **12 / 12 大地图子区域 (100%，含子地图共 13 个)** | 返回空列表 `result=0` |
| **13 张 0 行 `P_*/S_*` 配置表** | 见第 6 节逐表说明 | 涵盖登录自动拉取、打开 UI 触发、交互/结算回包及主动推送 | 客户端表为 0 行（部分表经 `DataTableFallback` 由 `C_*` 合并补齐） | 按活动/玩法抓包确认 | 状态持久化 + 默认配置 |

---

## 2. 怪物战斗属性 (`20908 → 20909`)

> 注：客户端 `Resources/Tables.bin` 中的 `S_BattleAttributeTable` 仅包含 305 行角色/通用属性；怪物的 `FightAttributeID`（`AttrId`）属性行不在客户端资源中，而是由服务端按 `BattleDataCipher` 密文下发。

### 2.1 下发协议
- **主下发协议**：`20908 CS_GET_BATTLE_DATA_REQ` (`msg.CS_Get_Battle_Data_Req`) → `20909 SC_GET_BATTLE_DATA_RSP` (`msg.SC_Get_Battle_Data_Rsp`)
  - 请求体携带 `battle_key`（客户端 `AssetLoadHandle`）及 `play_data { type, id, monsters, attr_ids }`。
  - 响应体 `data[]` 每项包含 `attr_id`、`result` 与加密后的字节流 `data`（`BattleDataCipher`：基于 `(RoleId, WorldId, AttrId)` 派生算法 `XXTEA(1)` / `AES-ECB(0)` / `RC4(2)` 与密钥）。
- **配套协议**：
  - `20910 CS_CLEAR_BATTLE_DATA_REQ` → `20911 SC_CLEAR_BATTLE_DATA_RSP`（清理已登记战斗数据）
  - `20912 CS_ALL_BATTLE_DATA_REQ` → `20913 SC_ALL_BATTLE_DATA_RSP`（拉取全部已登记战斗数据）

### 2.2 客户端触发机制
- **源码出处**：`s_CSM_BF_BattleFieldSystem.lua:LoadBattleFieldAssetsInternal` → `s_CSM_BF_SyncBattleDataSystem.lua:RequestBattleData`
- **触发方式**：**按需自动触发（战场资产预加载阶段分批请求，非登录全量下发）**。
  - 当玩家接近大世界怪物、触发剧情战斗或进入副本/深渊/通缉令关卡加载 `BattleFieldID` 资产时，C++ 层 `USPBattleFieldSystem.GetRequestBattleData_CPP` 提取该战场所涉及的怪物 `AttrId` 列表。
  - 客户端按每批最多 **20** 个 `attr_ids`（`Limit_Cut_Off = 20`）自动发送 `20908`（单次超时 `30s`）。
  - 断线重连（`OnEstablish`）时，客户端会调用 `FlushPendingBattleDataRequests` 自动重发尚未收到回包的批次。

### 2.3 当前进度与缺口
- 客户端 `Resources/BattleMonsters.json` 共扫描出 **369** 个怪物实例、**128** 个唯一 `AttrId`。
- 服务端配置文件：[config/monster-attributes.json](file:///F:/SP/SPServer/config/monster-attributes.json)（另含 `5` 组原型拟合参数 `archetypes`）。
- **已精确解密恢复（67 个，含 2026-12-29 多轮探测与实机合并补齐 40 个）**：
  ```
  4, 5, 6, 7, 15, 17, 101, 102, 103, 104, 1101, 1106,
  30001, 30003, 30010, 30020, 31001, 31002, 31003, 31004, 31005, 31006, 31010,
  32001, 32003, 32004, 33002, 33003, 33004, 34001, 34002, 34003,
  35001, 35002, 35003, 35004, 35007,
  36001, 36002, 36003, 36004, 36005, 36006, 36007, 36008, 37001,
  39001, 42001, 42002, 42010, 42011, 42012, 43001,
  70101, 71001, 72001, 73001, 73002, 73003, 75001, 76002, 77001, 78001, 78002,
  80101, 80201, 100011
  ```
- **仍缺失官服精确数据（61 个）**：
  ```
  1, 2, 10, 16, 1001, 1002, 1102, 1103, 1105, 9001, 9002, 9003, 9004, 9005,
  30002, 30004, 30005, 30006, 30101, 32002, 32005, 32006, 33001, 33005,
  34004, 34010, 34011, 38001, 38002, 39002, 39010,
  72002, 72003, 72004, 72005, 74001, 76001, 79001, 81001, 81002, 83001, 83002, 83003,
  100001, 100003, 100004, 100006, 100007, 100008, 100009, 100010, 100012, 100013,
  360070, 360080, 900101, 900201, 900301, 900401, 3100201, 9999004
  ```
- **补抓要点**：遇到对应怪物触发战场加载时记录 `20909` 以及当时的 `(RoleId, WorldId)`，使用 `BattleDataCipher.Decrypt` 解密后追加到 `config/monster-attributes.json` 的 `rows` 中。
- **官服上下文校验错误码（`EnmTextCode`）**：
  - `2909 ENM_TEXT_BATTLE_CONTEXT_NOT_EXIST`：副本地图 / 悬赏 / 世界 Boss 等实例玩法当前未进入，服务端会话中不存在对应活跃战斗上下文（需先进入对应玩法后才能查询 `20908`）；
  - `2913 ENM_TEXT_BATTLE_CONTEXT_INVALID`：`(play_data.type, play_data.id)` 玩法上下文不存在；
  - `2910 ENM_TEXT_BATTLE_CONTEXT_NOT_OPEN`：该上下文对当前账号进度未开放/未解锁；
  - `2911 ENM_TEXT_BATTLE_CONTEXT_MONSTER_INVALID`：`play_data.monsters` 不属于该上下文绑定的战场（不可用任意无关巡逻怪簇代发）；
  - `2912 ENM_TEXT_BATTLE_CONTEXT_ATTR_INVALID`：`play_data.attr_ids` 与该战场怪物的 `FightAttributeID` 不匹配。

---

## 3. 功能 NPC 坐标 (`P_FunctionalNPC_Com` / `P_FunctionalNPC_Com_QD`)

### 3.1 下发协议
- **按地图批量查询**：`24460 CS_NPC_POS_REQ` (`msg.CS_Npc_Pos_Req`, `{ map_ids }`) → `24461 SC_NPC_POS_RES` (`msg.SC_Npc_Pos_Res`, `{ result, npcs: NpcPos[] }`)
  - 每项 `NpcPos` 的 `pos`、`rot` 为世界坐标/欧拉角 `× 100` 的整数三元组 `Vector3Int`。
- **按 NPC ID 单点查询**：`24462 CS_NPC_POS_BY_ID_REQ` (`msg.CS_Npc_Pos_By_Id_Req`, `{ npc_ids }`) → `24463 SC_NPC_POS_BY_ID_RES` (`msg.SC_Npc_Pos_By_Id_Res`)

### 3.2 客户端触发机制
- **`24460 → 24461`（`s_Common_FunctionalNPC.lua`）**：
  1. **进入/切换地图加载阶段自动触发 (`InitMapData` / `nearby`)**：以角色出生点 `SpawnTransform` 为中心，按 `FindNearByRegionRange` 半径获取周边子区域 `MapIDs`，挂入加载 `WaitingList` 并自动发送 `24460`。
  2. **打开大地图 UI 时自动批量触发 (`OnBigMapPrepareData` / `explicit`)**：汇总当前宿主世界及其关联下水道世界（`GetCurrentHostAndSewerWorldIDs`）在 `P_MapDataTable` 中的**全部 `MapIDs`**，批量发送 `24460`。
     - *抓包提示*：独立 `WorldID` 的室内/子地图不在大世界宿主世界列表内，**仅打开大地图无法触发**，必须让角色实际传送进入对应室内地图才会触发其 `MapID` 的 `24460`。
  3. **运行期队列补发 (`OnCoreTick`) 与断线重连恢复 (`OnEstablish`)**：前一次在途请求结束后，自动合并发送 `WaitingMap` 中排队的 `MapIDs`。
- **`24462 → 24463`（`SM_Common_FunctionalNPC.lua:SetNPCNavigation`）**：
  - **任务/地图追踪 NPC 时按需触发**：当客户端需要对某个 `NPCID` 设置导航点，且本地复合表（`DataTableFallback`）中该行的 `Position` 为空时，单发 `24462` 查询其坐标。

### 3.3 当前进度
- 自带完整内联坐标的表（无需抓包）：
  - `P_FunctionalNPCTable`：**273 / 273**
  - `P_FunctionalNPCTable_Main`：**338 / 338**
  - `P_FunctionalNPCTable_QD`：**6 / 6**
- 服务端坐标覆盖文件：[config/functional-npc-positions.json](file:///F:/SP/SPServer/config/functional-npc-positions.json)（当前共 **1345** 条记录，含 2026-12-29 官服 `24461/24463` 补齐）。
- `P_FunctionalNPC_Com_QD`：**22 / 22 (100%)** 已恢复，缺口为 **0**。
- `P_FunctionalNPC_Com`：**985 / 985 (100%)** 已恢复，缺口为 **0**（注：其中 `115414`、`37130500403`、`38130000102` 这 3 个 ID 在官服原始返回中本身即为 `(0, 0, 0)`）。

#### 按 `MapID` 分布的 111 个缺失 NPC（14 张地图）

| `MapID` | 缺失数量 | 备注 |
| :--- | ---: | :--- |
| `101001001001` | 49 | 测试/开发地图，优先级最低 |
| `282001001001` | 11 | 室内/子地图（需实进地图触发 `24460`） |
| `279001001001` | 8 | 室内/子地图 |
| `277001001001` | 8 | 室内/子地图 |
| `281001001001` | 6 | 室内/子地图 |
| `402001001001` | 6 | 室内/子地图 |
| `280001001001` | 6 | 室内/子地图 |
| `278001001001` | 5 | 室内/子地图 |
| `401001002005` | 4 | 室内/子地图 |
| `303001001001` | 3 | 室内/子地图 |
| `201001001001` | 2 | 室内/子地图 |
| `302001001001` | 1 | 室内/子地图 |
| `400001001001` | 1 | 室内/子地图 |
| `206001001001` | 1 | 室内/子地图 |

完整 111 个缺失 NPC ID：
```
2004, 2005, 2007, 2008, 2009, 2010, 3001, 4001, 4003, 4004, 4005, 4006, 4007, 4008,
4009, 4010, 4011, 4012, 4013, 4014, 4015, 4016, 5001, 5002, 5003, 5004, 5005, 5006,
5007, 5008, 10001, 10002, 10004, 10005, 10006, 10007, 10008, 10009, 10010, 10011,
10012, 10013, 10014, 10016, 10017, 10018, 10019, 10020, 20101, 20102, 28101, 28103,
28201, 28202, 28203, 28204, 28205, 28206, 28404, 115414,
1003001, 1003002, 1003003, 1003004, 1030001, 1030002, 1030006, 1030007, 1030008,
1030020, 1030021, 2003005, 11010002, 40112599, 49283001, 49285001, 49285002,
280001001, 280001002, 280001003, 280001004, 280001005, 402101001, 402101002,
611712001, 611712002, 611712003, 611712004, 611712005, 611712006, 611712007,
611712008, 611712009, 611712010, 611712011, 611712012,
731305036, 731305037, 731305038,
7113040101, 7113040102, 7113040103, 7113040104, 7113040105, 7113040106,
7113040201, 7113040301, 7113040401, 7113040501,
37130500403, 38130000102
```

---

## 4. 巡逻怪簇坐标 (`P_PatrolMonsterClusterTable`)

### 4.1 下发协议
- **坐标配置**：`21503 CS_PATROL_MONSTER_POS_REQ` (`{ block_list }`) → `21504 SC_PATROL_MONSTER_POS_RES` (`{ result, monsters: MonsterPos[] }`)
- **刷新冷却状态**：`21500 CS_PATROL_MONSTER_REQ` → `21501 SC_PATROL_MONSTER_RES`（返回 `cd_monsters`）
- **冷却变更推送**：`21502 SC_PATROL_MONSTER_NTF`（`{ monster_id, cd_is_ok }`，服务端在线主动推送）

### 4.2 客户端触发机制
- **源码出处**：`s_BW_NPCM_NPCMonster_ServerData.lua:OnInitializeNetworkData`
- **触发方式**：**进入大世界网络初始化时自动全量触发**。
  - `SM_BW_NPCMonster` 初始化并挂入 `WaitingList("NPCMonster_ServerData")` 后，自动发送 `21500` 拉取冷却怪簇列表。
  - 同时遍历本地 `P_PatrolMonsterClusterTable` 汇总**全表所有唯一 `BlockID`**，一次性发送 `21503` 拉取全部 313 个怪簇的世界坐标与旋转。

### 4.3 当前进度
- 配置文件：[config/patrol-monster-positions.json](file:///F:/SP/SPServer/config/patrol-monster-positions.json)
- 覆盖情况：**313 / 313 (100%)**（全表 314 行中仅排除 `ID=0` 占位行）。
- 后续版本更新如新增 `BlockID` 或怪簇 ID，进入一次大世界即可自动触发 `21503 → 21504` 并按第 8 节 SOP 增量合并。

---

## 5. 破绽 / 揭露与行人流系统 (`Expose`)

### 5.1 下发协议
- **子区域揭发怪组与战斗权重**（服务端剥离表 `P_ExposeMonster.xlsx`）：
  - `20008 CS_EXPOSE_GET_MONSTER_LIST` (`{ subregion }`) → `20009 SC_EXPOSE_GET_MONSTER_LIST` (`{ result, subregion, npcgroup_data[] }`)
- **行人样条线揭发计数**：
  - 全量拉取：`20019 CS_EXPOSE_GET_LINE_DATA` (`{ line_ids }`) → `20020 SC_EXPOSE_GET_LINE_DATA`
  - 增量推送：`20021 SC_EXPOSE_LINE_UPDATE_NTF`
  - 跨天重置推送：`20022 SC_EXPOSE_LINE_RESET_NTF`
- **区域揭发数量统计**：
  - 全量拉取：`20023 CS_EXPOSE_GET_REGION_COUNT` (`{ region_ids }`) → `20024 SC_EXPOSE_GET_REGION_COUNT`
  - 增量推送：`20025 SC_EXPOSE_REGION_COUNT_CHANGE`
  - 跨天重置推送：`20026 SC_EXPOSE_REGION_COUNT_RESET`

### 5.2 客户端触发机制
- **`20008 → 20009`（`s_BW_E_ExposeBattleData.lua`）**：
  - **角色移动进入范围 / 时间天气变化动态触发**：`OnCoreTick` 每隔 `CheckRegionInterval` 以角色当前坐标为中心、半径 `CheckRadius = 40000`（400m）检测周边子区域，对 `P_SubRegionNPCGroup` 中存在且未缓存的 `SubRegionID` 自动发 `20008`。
  - 游戏内时间段切换、天气切换或重连 `OnEstablished` 时会置 `bForceUpdate = true`，强制刷新当前范围内的全部子区域。
- **`20019 → 20020` 与 `20023 → 20024`（`s_BW_NPCFlow_Manager.lua:OnInitialize`）**：
  - **进入大世界初始化时自动触发**：筛选 `P_LineMonsterLimitData` / `P_RegionMonsterLimitData` 中 `MapCfgID == CurrentWorldID` 且 `LimitCount > 0` 的 ID 列表自动批量发送请求；后续计数变化与跨天重置由服务端主动推送 `20021/20022/20025/20026`。

### 5.3 当前进度
- 配置文件：[config/expose-defaults.json](file:///F:/SP/SPServer/config/expose-defaults.json)
- 已包含全局 `lineDataB64`（`20020`）与 `regionCountB64`（`20024`）。
- 已完整覆盖 **13** 个子区域的 `20009 SC_EXPOSE_GET_MONSTER_LIST`（2026-12-29 官服探测补齐 `100001001004` 与 `100001002004`，大地图缺口为 **0**）：
  - 大地图（**12 / 12, 100%**）：`100001001001`, `100001001002`, `100001001003`, `100001001004`, `100001002001`, `100001002002`, `100001002003`, `100001002004`, `100001002005`, `100001002006`, `100001004001`, `100001004002`
  - 子地图：`211001001001`

---

## 6. 客户端 0 行空表（13 张 `P_*/S_*` 表）下发协议与触发方式

以下 **13 张**表在当前客户端 `Resources/Tables.bin` 中均为 **0 行**，现补充其内嵌 Protobuf 结构、下发/关联协议与客户端触发时机：

| 表名 | 主要字段 | 关联 / 下发协议 (`CS → SC` / `NTF`) | 触发方式 | 现状说明 |
| :--- | :--- | :--- | :--- | :--- |
| `P_BattleLevelTable` | `ID`, `push_game_time[]`, `TrainingOverrideID` | `10145 CS_CHARACTER_OVERRIDE_LIST_REQ` → `10146` + 推送 `10147/10148`；<br>`20902 CS_LEAVE_BATTLE` → `20903` + 推送 `20007 SC_GAMETIME_SLIP_NTF` | **登录建连自动触发** `10145`；**战斗结算发送 `20902`** 后推送 `20007` | 客户端 `_StartBattleCharacterOverride` 读不到该行时跳过本地覆写 |
| `P_ChallengeStageActivityLevel` | `ID`, `ActivityID`, `PreLevelID`, `UnlockAfterStartDay`, `Condition1~3Value`, `TargetMapID` | `23950 CS_CHALLENGE_STAGE_DATA_REQ` → `23951`；<br>`23952/23953` 开始；`23954/23955` 结算；`23956/23957` 领奖 | **打开闯关活动界面 (`InitNetData`) 或重连 (`OnEstablish`)** 触发 `23950`；点击开战/结算/领奖分别发 `23952/23954/23956` | 当前 1.0 客户端尚未开放对应活动，开放时随热更下发 |
| `P_ChallengeStageActivityReward` | `ID`, `ActivityID`, `LevelIDList[]`, `Type`, `Param1`, `Drop` | `23950 → 23951`（`reward_states`）；<br>`23956 CS_CHALLENGE_STAGE_REWARD_REQ` → `23957` + 推送 `10212/10217` | 同上；点击领取星级奖励发送 `23956` | 同上 |
| `P_CompendiumAwardTable` | `ID`, `CompendiumID`, `Target`, `Award[]` | `10930 CS_COMPENDIUM_GET_DATA` → `10931`；推送 `10932`；<br>单领 `10933/10934`；一键领奖 `10935/10936` + 推送 `10212/10217` | **登录进入图鉴网络生命周期 / 首次打开图鉴 UI** 触发 `10930`；解锁新条目主动推 `10932`；点击领奖发 `10933/10935` | 客户端 `s_CSM_C_Compendium_Manager.lua` 依赖该表构建奖励索引 |
| `P_DropCondition_Mono` | `ID`, `Type`, `Param1[]`, `Param2[]` | 无独立查询协议；体现于 `20102/20103/20104`、`20902/20903`、`22600/22601` 及 `10212/10217` | **玩家采集/开箱、战斗结算、领副本奖励发包后**，由服务端实时计算回包 | 纯服务端条件表，客户端 Lua 零引用 |
| `P_ShopRefreshTable` | `ID(ShopID)`, `RefreshType`, `RefreshNum` | `10400 CS_SHOP_GOODS` → `10401`；`10405 CS_MULTI_SHOP_GOODS` → `10406`；购买 `10402/10403`（商城另走 `24050/24051` + 推送 `24052`） | **与商店 NPC 对话 / 打开商店 UI** 按需触发（有 `ShopGroup` 发 `10405`，否则发 `10400`） | 纯服务端 NPC 商店刷新配置（房产商店另有非空 `P_HouseShopRefreshTable` 6 行） |
| `P_SnowballConfig` | `ID`, `Key`, `Value` | **无业务协议** | 仅客户端内部开发测试模块 `ModuleType.SnowballTest = 47`（`g_GMSystem.lua`）引用 | 常规游玩不会触发，无需抓包 |
| `P_TaskLocalVar_DailyTask` | `ID`, `TaskType`, `TaskID`, `VarValue`, `VarName` | `10300 → 10301`、`10318 → 10319`、推送 `10302`；<br>修改：`10328 CS_TASK_LOCAL_VAR_UPDATE_REQ` → `10329` | **登录初始化**自动发 `10300`；任务脚本调用 `Req_TaskLocalVarUpdate(..., persist=true)` 时发 `10328` | 当前仅主线 `P_TaskLocalVar_QuestMain` 有 1 行，日常未使用持久化局部变量 |
| `P_TaskLocalVar_POIQuest` | 同上 | 同上 | 同上 | POI 支线当前未使用持久化局部变量 |
| `P_TaskLocalVar_Wanted` | 同上 | 同上 | 同上 | 通缉令当前未使用持久化局部变量 |
| `P_TaskPersistentTable_DailyTask` | 持久化实体清单 | 关联状态：`10300 → 10301`、`21150 CS_DAILY_MISSION_QUERY` → `21151` | **登录初始化**发 `10300`；**打开日常界面 / 登录**发 `21150` | **客户端已内置完整数据**：`DataTableFallback.lua` 自动合并 `C_TaskPersistentTable_DailyTask`（1 行） |
| `P_TaskPersistentTable_Wanted` | 持久化实体清单 | 关联状态：`10300 → 10301`、`21000 CS_WANTED_OUTSIDE_DATA` → `21001`、`21005 → 21006` | **登录**发 `10300`；**打开通缉令界面 / 进入悬赏**发 `21000` / `21005` | **客户端已内置完整数据**：`DataTableFallback.lua` 自动合并 `C_TaskPersistentTable_Wanted`（13 行） |
| `S_HouseMailTable` | `ID(MailID)`, `HouseID[]`, `Days` | 新邮件推送 `20612 SC_MAIL_ADD_DEL_NTF`；<br>列表 `20600 CS_MAIL_GET_LIST` → `20601`；阅读/领奖 `20602/20604/20610` | 购置房产（`20502`）开业并跨指定天数后，**跨天在线时服务端主动推 `20612`**；**登录或打开邮箱 UI** 发 `20600` | 纯服务端房产跨天邮件模板，客户端 Lua 零引用 |

### 6.1 补充说明（Lua 源码出处）
- **`P_BattleLevelTable`**：`s_CSM_PDD_OverrideData.lua:_OnEstablish` 自动请求 `10145`；`s_CSM_BF_BattleFieldSystem.lua:_StartBattleCharacterOverride` 读取该表决定是否开启本地角色覆写。
- **`P_ChallengeStageActivityLevel` / `P_ChallengeStageActivityReward`**：`s_CSM_CA_ChallengeActivityCommon.lua`（`InitNetData`、`OnEstablish`、`RequestStartLevel`、`RequestClaimReward`）。
- **`P_CompendiumAwardTable`**：`s_CSM_C_Compendium_Manager.lua:RequestCompendiumDataIfNeed` → `s_CSM_C_Compendium_NetWork.lua`（`10930`、`10932`、`10933`、`10935`）。
- **`P_ShopRefreshTable`**：`s_Common_ShopMain.lua:InitShopNetData`（`10400` / `10405`）。
- **`P_TaskLocalVar_*`**：`s_CSM_TS_TaskLocalVar.lua:Req_TaskLocalVarUpdate`（仅当 `persist == true` 时发 `10328`）。
- **`P_TaskPersistentTable_*`**：`DataTableFallback.lua` 的 `Composites` 映射将 `P_*` 与对应 `C_*` 客户端表自动合并加载。

---

## 7. 其他服务端动态下发数据速查

除上述缺口外，以下高频玩法数据同样由服务端在运行期下发（已实现）：

| 数据类型 | 下发协议 (`CS → SC` / 推送 `NTF`) | 客户端触发时机 |
| :--- | :--- | :--- |
| **临时试玩角色与队伍** | `23300 CS_TMPCHARACTER_LIST_REQ` → `23301`；推送 `23302`（添加）/ `23303`（移除） | 登录初始化拉取 `23300`；进入/离开剧情副本图（如《档案》`207001001001`）由服务端自动推送 `23302/23303` |
| **大世界采集物与宝箱状态** | `20100 CS_COLLECTION_GET_LIST` → `20101`；操作 `20102/20103`；推送 `20104` | 登录初始化拉取 `20100`；采集、开锁或战斗解锁后回包 `20103` 或主动推送 `20104` |
| **房产商店随机商品** | `20525 CS_HOUSE_SHOP_INFO_REQ` → `20526`；刷新 `20527/20528`；通知 `20531` | 打开房产商店 UI 时发 `20525`；点击手动刷新发 `20527` |

---

## 8. 官服抓包与合并标准流程 (SOP)

1. 使用启动器（`SPClientLauncher`）关闭重定向、开启捕获，连接官服并按触发条件操作：
   - **补怪物属性（`20908 → 20909`）**：进入包含第 2 节缺失 `AttrId` 的大世界遭遇战/副本/通缉令，触发战场资产加载。
   - **补 NPC 坐标（`24460 → 24461`）**：大世界开图已覆盖主世界；对于第 3 节剩余的室内/子地图 `MapID`，需**实际传送进入该室内地图**（或对指定 NPC 发起导航触发 `24462 → 24463`）。
   - **补巡逻怪簇坐标（`21503 → 21504`）**：进入大世界即可自动触发全量请求（当前 313/313 已完整，版本更新后复跑即可）。
   - **补 Expose 揭发怪组（`20008 → 20009`）**：传送或步行进入大地图 **`100001001004`**、**`100001002004`** 的 400m 范围内停留数秒（或切换时间/天气强制刷新）。
   - **补活动/商店/邮件 0 行表**：在官服开放对应活动或触发跨天开业邮件后，按第 6 节对应界面/操作抓取回包。
2. 从 `<游戏根目录>/SilverPS/captures/official/packets/*.jsonl` 提取对应 `cmd` 的 `SC_*` 响应并解码合并至 `config/*.json`：
   - `config/functional-npc-positions.json`（`positions` 字典）
   - `config/patrol-monster-positions.json`（`positions` 字典）
   - `config/expose-defaults.json`（`monsterListBySubregionB64` / `lineDataB64` / `regionCountB64`）
   - `config/monster-attributes.json`（`rows` 字典，需用抓包当时的 `(RoleId, WorldId)` 解密 `BattleDataCipher`）
3. 合并完成后执行验证门禁：
   ```powershell
   $env:PALACE_BATCH = "1"; & "F:\SP\SPServer\Check-Server.cmd"
   powershell -ExecutionPolicy Bypass -File "F:\SP\SPServer\Tools\Aot\Test-NativeAot.ps1" -Replay
   ```
   确认 `Check-Server.cmd` 退出码 `0`、Native AOT 零业务代码 `IL2026`/`IL3050` 警告、回放校验 `MISSING=0` 且 `FAIL=0`。
