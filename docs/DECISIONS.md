# 关键决策

## D1. 基于上游源码 fork，而不是包装原版 exe

原因：

- 原版 exe 是单文件发布，无法安全合并内部逻辑
- 上游源码公开、规模可控（约 22 个 C# 文件、4,500 行）
- 只有 fork 才能真正做到单进程、单状态、单入口
- 上游最后提交 2026-05-11，版本 1.0.1，近期基本停更

## D2. 与上游更新分离

- 不保留指向 `Enkianssus/BiliNCM-Bot` 的自动更新源
- 不自动跟随上游 release
- 需要时手动 cherry-pick
- 本项目自行版本化和发布

边界：

- 脱离上游代码/发布：是
- 脱离 B站/网易云接口：否，仍需维护

## D3. .NET 10 / win-x64

- 上游目标框架为 `net10.0-windows`
- 使用本地 .NET 10 SDK 构建，不改系统 .NET 5
- 最终发布为 self-contained single-file win-x64

## D4. 一个端口 5566

- OBS 点歌队列浮层只填 `http://127.0.0.1:5566/queue`（旧根路径 `/` 自动 302 跳转）
- 设置页 `http://127.0.0.1:5566/settings`
- 原 5555 的所有 API 已迁移到 5566
- 5555 不再监听，也不再有旧网页入口
- 不再需要 PowerShell 关闭 5555 窗口

## D5. 队列语义以旧 Companion 为准

- 当前歌曲不打断
- 网易云播放列表为最终顺序
- 手动拖拽/删除优先
- 重复点歌合并
- 强制插队/强制播放已删除；切歌仅主播和房管可用
- 这些规则直接进入 C# `CompanionQueueEngine`，不再保留伴随进程

## D6. 旧项目不原地改造

- 当前 `BiliNCM_Companion` 保持可用
- 新项目 `BiliNCM-Deck` 独立 git 仓库
- 新项目稳定后再决定是否替换便携版

## D7. 许可与归属

- 保留上游 MIT 声明、项目来源和 NOTICE
- 新项目以 BiliNCM Deck 名义发布
- 不暗示与 B站/网易云官方有关

## D8. 转向 AI 电台 DJ / 虚拟主播（2026-12-25）

- 目标从“发送弹幕互动”升级为“AI 电台 DJ”：TTS 语音输出、Galgame 对话框、虚拟形象、歌曲报幕、空闲话题
- 保留 B 站弹幕/进房/礼物输入基础、网易云队列、LLM 客户端、密钥保护、日志、模拟/演练、OBS 浮层
- `v1.1.3` 作为当前小版本发布（详见 D12）；`v1.1.2` 为上一稳定版

## D9. B 站进房/关注事件兼容 INTERACT_WORD_V2

- B 站已将旧 `INTERACT_WORD` 替换为 `INTERACT_WORD_V2`，`data.pb` 是 base64 protobuf
- 字段：1=uid、2=uname、5=msg_type、6=roomid、7=timestamp
- 解析后转换为内部 `INTERACT_WORD` 事件；保留旧事件兼容
- 天选时刻 `ANCHOR_LOT_AWARD` 是中奖名单，不是礼物投喂，必须忽略且不触发礼物感谢

## D10. 音频频谱采用 WASAPI Loopback + OBS 浏览器源

- 使用项目已有 NAudio 的 `WasapiLoopbackCapture` 捕获系统默认输出设备
- 后台 FFT 计算 64 频段 + 96 点波形，通过 `/api/spectrum/state` 提供 JSON
- 新增透明 OBS 页面 `/spectrum`，支持 `mode=bars|wave|both` 等 URL 参数
- 不依赖网易云内部音频接口，音乐和 TTS 等系统声音都能显示

## D11. 启动关键路径不等待网易云 CDP

- NCM CDP 探测/重启和队列引擎初始化移到后台任务
- 主线程优先启动 5566 服务、托盘、前端页面、B 站连接
- CDP 探测使用共享 HttpClient 与短超时，避免网易云无响应时启动阻塞数十秒

## D12. 1.1.3 小版本固定范围（2026-12-31）

- 固定为小版本 `1.1.3`：保留自动欢迎、定时公告、频谱/波形、启动优化、托盘顺序、精简直播互动页与演练模式
- 移除 AI 聊天（唤醒词、DeepSeek/Key/预算、测试接口、AI 日志/测试）
- 移除礼物感谢和关注感谢（礼物 V2 协议未适配，统一留到后续 TTS 语音答谢）
- 保留 `LlmClient.cs`、`SecretStore.cs` 作为内部待用模块，不暴露到 1.1.3 页面/API
- WebView2 桌面窗口不放入 1.1.3，计划在 1.2.0 单独开发
- 1.1.3 必须经用户手动验收并明确确认后才能 commit/push/release
- 1.1.3 已于 2027-01-01 发布；后续版本路线与任务卡统一记录在 `docs/ROADMAP.md`

## D13. 后续版本顺序（2027-01-01）

- `v1.2.0`：WebView2 桌面外壳，不改变现有业务功能与 OBS 地址；待用户手动验收
- 网易云兼容性审计可与桌面壳并行准备，`--check` 诊断统一纳入该任务
- `v1.3.0`：TTS + 电台 MVP（SpeechQueue、TTS、LLM 对话、Galgame 对话框浮层）
- `v1.4.0`：歌曲报幕、空闲话题、语音答谢、虚拟形象
- 发布规则不变：本地实现/构建 → 用户手动验收 → 明确确认 → commit/push/release
