# BiliNCM Deck 交接说明

## 当前版本

- 当前版本：**v1.1.3**（已发布）
- 上一稳定版：**v1.1.2**
- Release：<https://github.com/DDG-LAL/BiliNCM_Deck/releases/tag/v1.1.3>
- 提交：`eaceb6d`；标签：`v1.1.3`
- 发布资产：
  - `BiliNCM-Deck-v1.1.3-win-x64.zip`（SHA256 `972F359EE4E1369D66920259DC03575140920BDDD8749C996A57CB76246A89F6`）
  - `BiliNCM-Deck-v1.1.3-win-x64.zip.sha256`
  - `BiliNCM-Deck-Updater.exe`
- 版本号已更新到 `src/BiliNCM-Deck/BiliNCM-Deck.csproj` 和 `src/BiliNCM-Deck.Updater/BiliNCM-Deck.Updater.csproj`
- 本地构建必须使用 `C:\Users\MI\.dotnet10\dotnet.exe`（PATH 中的 `dotnet` 是 .NET 5）

## 1.1.3 固定范围

### 保留

- 自动欢迎：`INTERACT_WORD_V2` protobuf 解析已修复并经用户真实直播验证
- 定时公告：日志确认正常运行，支持间隔/随机范围/随机模式/多行内容
- 音频频谱 / 波形：`/spectrum` + `/api/spectrum/state`，WASAPI Loopback + FFT，已人工验证
- 启动速度优化：NCM CDP 探测/队列引擎移出启动关键路径，后台初始化
- 托盘菜单顺序与“直播互动”入口
- 精简后的直播互动页面（仅自动欢迎、定时公告、日志、运行状态）与演练模式
- 隐藏的 `LlmClient.cs` / `SecretStore.cs` 内部模块，供后续 TTS 电台复用（不暴露 UI/API）

### 已移除

- AI 聊天：唤醒词、DeepSeek/API Key 配置、预算、`test-llm`、`reset-budget`、AI 日志/用量写入、AI 测试
- 礼物感谢：礼物处理、模板/感谢语/最低价值/免责/聚合、礼物模拟、礼物测试
- 关注感谢：关注处理、模板/感谢语/模拟、关注测试
- 旧配置中的 `ai`、`giftEnabled`、`followEnabled` 等字段加载时忽略，保存后不再写出

## 当前实现摘要

- `InteractionConfig`：精简为欢迎 + 公告配置（`schemaVersion=2`，兼容旧 `thanks` 结构）
- `InteractionService`：只处理 `INTERACT_WORD` 进房事件（由 V2 解析后转换）和定时公告；队列/日志/演练模式保留
- `BiliLiveEventParser`：`INTERACT_WORD_V2` base64 protobuf 解析
- `AudioSpectrumService` + `web/deck/BiliNCM-Spectrum.html`：频谱/波形 OBS 浮层
- `Program.cs`：启动时先启动 5566/托盘/连接/页面，NCM CDP 与队列引擎后台启动；只转发进房事件给互动服务
- 文档/测试同步更新

## 验证状态

- Release 构建：0 错误
- 自动测试：`tests/InteractionTests` **34 PASS / 0 FAIL**
- 2026-12-31 用户测试日志确认：欢迎事件与定时公告均有 `queued`/`sent` 记录；无 AI/礼物/关注相关新记录
- 设置页 UI 微调已完成：标题“设置”、新增“直播互动与浮层”入口方格、点歌队列预览区按钮/文案调整、频谱模式按钮默认 bars
- 用户已手动验收确认 1.1.3（自动欢迎、定时公告、精简页面、频谱、设置页微调）
- 已按用户明确确认完成 commit / tag / push / GitHub Release，并核对 Release 资产与 `/health` 版本
- 房管权限已通过真实房管账号验证

## 下一步

1. **v1.2.0 WebView2 桌面外壳**：本地搭建并等待用户手动验收；验收通过前不发布
2. 网易云兼容性审计（版本检测、`--check` 诊断、3.x 兼容评估）
3. **v1.3.0 AI 电台/TTS MVP**：TTS 服务、SpeechQueue、LLM 对话、Galgame 对话框浮层
4. **v1.4.0 电台内容 + 虚拟形象**：歌曲报幕、空闲话题、语音答谢、静态立绘/口型
5. 后续路线、需求与验收任务卡见 [ROADMAP.md](ROADMAP.md)
