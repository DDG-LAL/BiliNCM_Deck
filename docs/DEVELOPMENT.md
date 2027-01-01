# 开发与实现记录

> 本文供开发和维护记录使用。普通用户请先看项目根目录的 `README.md`。

## 项目目标

- 一个进程、一个便携包，尽量降低直播时的部署和维护成本
- 只监听 `127.0.0.1:5566`，OBS 浮层、设置页和内部 API 统一入口
- 队列以网易云播放列表为准，当前歌曲不被打断
- 保留主播/房管的切歌、移除、置顶和暂停点歌能力
- 不提供强制插播、强制播放和自动更新

## 目录结构

```text
src/BiliNCM-Deck/           主程序
src/BiliNCM-Deck.Updater/   独立更新器（net48，小型 exe）
src/BiliNCM-Deck/web/deck/  5566 浮层与设置页
src/BiliNCM-Deck/web/ncm/   网易云 CDP 操作脚本
src/BiliNCM-Deck/LyricsService.cs  歌词抓取、LRC 解析、外部同步源与播放位置
src/BiliNCM-Deck/UpdateService.cs  GitHub 版本检查与更新状态
docs/                       架构、决策、交接、回归与发布记录
packaging/                  便携包启动/停止脚本和说明
tools/                      构建、发布和冒烟测试脚本
tests/InteractionTests/     直播互动/事件解析/频谱 JSON 自动测试
.opencode/                  项目级 OpenCode 子 Agent 与命令
AGENTS.md                   项目常驻规则
opencode.jsonc              OpenCode 权限与 worktree 配置
```

> 旧 `reference/` PowerShell 脚本已移除；旧实现保留在 Git 历史中。当前固定为 1.1.3 小版本：直播互动只保留自动欢迎与定时公告，AI 聊天/礼物感谢/关注感谢已移除；`LlmClient.cs`/`SecretStore.cs` 作为后续 TTS 电台的内部待用模块保留。

## 构建与发布

需要 .NET 10 SDK（目标框架 `net10.0-windows`）。Updater 目标为 .NET Framework 4.8，编译时通过 ReferenceAssemblies 包引用。

```powershell
# 本机 PATH 中的 dotnet 是 .NET 5，需使用 .NET 10 SDK
$dn = 'C:\Users\MI\.dotnet10\dotnet.exe'

# Debug / Release 构建
& $dn build .\src\BiliNCM-Deck\BiliNCM-Deck.csproj -c Release

# 自动测试
& $dn run --project .\tests\InteractionTests\InteractionTests.csproj -c Release

# 独立 Updater（Release）
& $dn build .\src\BiliNCM-Deck.Updater\BiliNCM-Deck.Updater.csproj -c Release

# 生成 self-contained 便携包到 publish\（会一并构建 Updater）
powershell -ExecutionPolicy Bypass -File .\tools\publish.ps1

# 冒烟测试
powershell -ExecutionPolicy Bypass -File .\tools\smoke-test.ps1 -Exe .\publish\BiliNCM-Deck.exe
```

发布前注意：

- `tools\publish.ps1` 会删除并重建 `publish\`；先备份 `config.json`、`overlay-config.json`、`overlay-assets\` 和日志
- GitHub Release 的 zip 不应包含 `config.json`、`overlay-config.json`、`lyrics-config.json`、`ncm-path.txt`、`overlay-assets\`、`deck.log`、`danmaku.log`、`crash.log`、`update-state.json` 或 PDB
- Release 附件固定包含 zip、zip.sha256 和 `BiliNCM-Deck-Updater.exe`
- 版本号在 `src/BiliNCM-Deck/BiliNCM-Deck.csproj` 和 `src/BiliNCM-Deck.Updater/BiliNCM-Deck.Updater.csproj` 中维护
- 发布后确认 `/health` 返回的 `version` 与 tag 一致
- 发布 zip 附 SHA256 校验文件

## 当前技术结构

- 单进程 WinForms + WPF 混合；托盘由 `TrayHost.cs` 管理
- `DeckServer.cs` 提供 5566 HTTP API、设置页、浮层和内部兼容接口
- `CompanionQueueEngine.cs` 维护 bot 队列与 NCM 队列的状态机
- `NcmCdp.cs` 通过网易云 CDP 端口 `9222` 操作播放列表
- `DanmakuLog.cs` / `DeckLog.cs` 分别记录全量弹幕和运行日志
- `BiliLiveEventParser.cs` 解析 `INTERACT_WORD_V2` 的 base64 protobuf；旧 `INTERACT_WORD` 仍兼容
- `AudioSpectrumService.cs` 用 NAudio WASAPI Loopback 捕获系统音频，提供 FFT 频谱/波形 JSON
- `web/deck/BiliNCM-Spectrum.html` 是透明背景的 OBS 频谱/波形浮层（`/spectrum`）
- `LyricsService.cs` 负责网易云/LRCLIB 歌词、LRC 解析和播放位置计算
- `web/deck/BiliNCM-Lyrics.html` 是独立歌词浮层，播放位置随网易云状态校正
- `UpdateService.cs` 检查 GitHub Release、保存 48 小时检查状态和忽略版本
- 启动关键路径不等待网易云 CDP；CDP 探测与队列引擎在后台初始化
- `src/BiliNCM-Deck.Updater` 是独立更新器：等待 Deck 退出、校验 SHA256、备份、替换、重启和回滚
- B 站弹幕 WebSocket 支持 Brotli 批量包，递归解析内层包和多条 JSON

## 已移除的旧内容

- 5555 端口和旧网页入口已完全移除，原 API 迁移到 5566
- `立即点歌`、`插队点歌`、`立即播放`、`强制播放`、`插队` 等强制插播/播放命令已删除
- `ForcePlaySongAsync` 和旧监控/雷达强制逻辑已删除
- Velopack 自动更新依赖已移除
- `SkipPermission` 是旧配置遗留字段，当前不参与切歌判定；切歌固定只允许主播和房管

## 队列与实现细节

- [目标架构](ARCHITECTURE.md)
- [关键决策](DECISIONS.md)
- [队列语义移植](QUEUE-PORT.md)
- [交接说明](HANDOFF.md)
- [POC 验收](POC.md)

## 回归与发布记录

- [Phase 2/3 回归清单](REGRESSION.md)
- [Phase 2/3 当前状态](PHASE2-PENDING.md)
- [后续路线与任务卡](ROADMAP.md)
- [v1.1.3 发布说明](RELEASE-v1.1.3.md)
- [v1.1.2 发布说明](RELEASE-v1.1.2.md)
- [v1.1.1 发布说明](RELEASE-v1.1.1.md)

## 已知限制

- 重启 Deck 会清空浮层待播列表；NCM 中已存在的待播副本不会自动恢复跟踪
- `置顶` / `优先` 只匹配歌名或点歌人昵称，不匹配歌手名
- 房管权限已通过真实房管账号验证
- 网易云音乐目标版本为 2.10.13；3.x 不兼容
- 后续版本路线与开发/验收任务卡见 [ROADMAP.md](ROADMAP.md)
