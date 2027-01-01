---
description: 发布前只读核查，不执行推送或发布
agent: verifier
subagent: true
---

检查版本号、`git status`、Release 构建、自动测试、验收清单以及发布包是否包含运行配置或日志。只返回检查报告，不要执行 `git push`、打 tag 或创建 GitHub Release；必须等待用户明确确认。
