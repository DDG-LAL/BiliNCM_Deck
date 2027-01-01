# BiliNCM Deck 项目规则

## 当前方向

当前固定为 **v1.1.3 小版本**：

- 保留：自动欢迎（`INTERACT_WORD_V2`）、定时公告、音频频谱/波形（`/spectrum`）、启动优化、托盘顺序、精简直播互动页/演练模式
- 已移除：AI 聊天、礼物感谢、关注感谢（页面/API/配置/测试均不再暴露）
- 内部保留但不暴露：`LlmClient.cs`、`SecretStore.cs`，供后续 TTS 电台复用
- 后续方向：AI 电台 DJ / 虚拟主播（TTS、Galgame 对话框、虚拟形象、歌曲报幕、空闲话题）；WebView2 桌面壳计划在 1.2.0
- 未发布的新功能只有在用户明确验收并确认后才能提交、推送、发布

## 必读文档

- 当前状态与下一步：`docs/HANDOFF.md`
- 关键决策与方向：`docs/DECISIONS.md`
- 架构：`docs/ARCHITECTURE.md`
- 回归清单：`docs/REGRESSION.md`
- 直播互动验收（当前过渡功能）：`docs/ACCEPTANCE-INTERACTIONS.md`

## 构建与验证

本机 PATH 中的 `dotnet` 是 .NET 5，不能构建本项目；必须使用：

```powershell
& 'C:\Users\MI\.dotnet10\dotnet.exe' build .\src\BiliNCM-Deck\BiliNCM-Deck.csproj -c Release
& 'C:\Users\MI\.dotnet10\dotnet.exe' run --project .\tests\InteractionTests\InteractionTests.csproj -c Release
```

- 测试成功标志：输出 `ALL INTERACTION TESTS PASSED`
- 演练模式：`publish\BiliNCM-Deck.exe --interaction-dry-run --no-browser`
- 发布/部署到 `publish` 时不得覆盖或删除 `config.json`、`lyrics-config.json`、`overlay-config.json`、`overlay-assets\`、`interaction-config.json`、`interaction-usage.json`、`ncm-path.txt` 和运行日志

## 硬性规则

- 发布流程：本地实现和构建 → 用户手动验证 → 用户明确确认 → 才能 commit/push/发布
- 未经用户明确确认，禁止 `git push`、打 tag、创建 GitHub Release
- 仅原生 C# 实现；不复制或打包 GPL Danmuji 代码
- 不使用 Ollama；仅 A 方案（Deck 调用外部 LLM），默认 DeepSeek Flash，支持自定义 OpenAI 兼容接口
- 不在日志、API 响应、对话或提交中输出完整 API Key、Cookie、SESSDATA
- 本地服务只监听 `127.0.0.1:5566`；点歌队列浮层 OBS 地址为 `/queue`，不要填 `/settings`
- 修改互动/音频功能后在 `publish` 本地验证；真实直播发送和人工验收由用户完成
- 进房事件优先兼容 `INTERACT_WORD_V2`（base64 protobuf `data.pb`），并保留旧 `INTERACT_WORD` 回退
- 1.1.3 不再处理礼物/关注/AI 聊天事件；不要重新加入相关 UI 或 API

## 工作流

1. 先明确范围、验收标准和涉及文件，再实现
2. 需要大范围搜索时使用只读 `explore`；实现由主 `build` Agent 完成
3. 共享文件不要并行修改；独立模块才使用 worktree/独立工作会话
4. 完成后运行 `/verify`（构建 + 自动测试），再运行 `/review`（只读审查）
5. 阶段结束运行 `/handoff` 更新 `docs/HANDOFF.md`
6. 用户手动验收并明确确认后，才进入发布流程；`/release-check` 只读核查，不执行推送
