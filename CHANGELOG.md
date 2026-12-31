# 更新日志

> 本文件记录各版本的更新介绍；`release.yml` 在发布 Release 时会读取对应版本的条目作为发布说明的「更新介绍」部分。

## [1.2.0] - 2026-12-31

### 新增功能

- **订阅源存活率**：仓库记录连续有效起始时间、累计检查/有效次数与历史存活率；桌面健康列悬浮显示「连续有效 X 天 · 存活率 Y%（n/m）」，Web 状态与 manifest 同步携带。
- **节点质量评分（0-100）**：速度 70% + 媒体解锁 20% + 存活 10%；提供延迟/稳定性数据时改用 55/15/10/10/10 归一化权重（无数据自动回落）。
- **家宽识别 + fraudScore**：从 IP 风险文本解析欺诈分（0-100，低/中/高），按组织/ASN 关键词判定家宽/机房，节点列表显示。
- **源健康仪表盘 + Webhook 通知**：对比前后轮来源状态，识别失效/恢复/新有效来源，生成 `proxynodehub.health.v1` JSON POST 到 Webhook；新增 `/api/health`、`/api/notifications` 与 WebUI「源健康」页（摘要、趋势条、仓库健康表、通知表单）。
- **机场池自动发现**：Telegram 频道订阅链接 + 本轮订阅汇入候选池，URL 规范化去重、失效冷却 14 天、容量 500；headless 输出 `airport-pool.json`。
- **多格式输出**：合并订阅支持 **sing-box JSON** 与 **Clash YAML**（与 Base64 并列，导出对话框可选）。
- **分级输出 + manifest.json**：headless 每轮写出机读索引（`files` 清单、`groups` 有效/失效/未知、`repositoryIndex`、`bySubscriptionType` 分桶）。
- **评分可解释**：`ExplainScore` 拆为 7 个带标签分项，Score 列悬浮显示「分项 = 总分」及两套分数说明。
- **错误可读**：GitHub 限流错误附带「配额约 N 分钟后重置」/「请约 N 分钟后可再试」。
- **WebUI 移动端响应式**：≤699px 输入控件 16px（防 iOS 聚焦缩放）、横屏安全区、窄屏布局；≤420px 极窄屏细化；横向滚动容器惯性滚动。
- **Telegram 增量**：缓存 TTL 6 小时清理 + 容量上限 64 + 250ms 请求节流；新增消息 id 游标（最大 id 未变时复用缓存）。
- **导出合并容错**：单条链接下载失败（如 404）跳过并计数，不再中止整个合并；头部显示「跳过失败 N 条」。

### 修复

- 桌面表格 13 列对齐（补 Health 列值，提取 `BuildRowValues`/`HealthText`）。
- Codeberg README 捕获组越界（5→4）。
- KernelDialog 自定义内核目录 Yes/No 判定错误。
- `sourceValid` 需存在已验证节点（`NodeCount>0`）。
- 日志按内容时间戳清理（不再依赖文件 mtime）；日志改为内存缓冲批量落盘，Load 前与退出时 flush。
- SearchHistory / SpeedTestStore 并发加锁。
- SubCheckKernel Rollback 先移后验，失败可恢复。
- SpeedTestRunner KeepRounds 生效；downloadCache 逐项淘汰最旧 64 条。
- Settings Load/Save 失败记录 `LastError` 并可观测。
- 自定义特征码接入分析流程；特征库导入支持文档示例的 snake_case 字符串枚举。
- vmess 指纹：补 base64 padding 并修正前缀切片（`value[7..]`→`value[8..]`），此前 vmess 指纹恒为 null、合并去重时 vmess 节点被丢弃。
- sing-box outbound 无 `tls` 字段视为未启用；NodeParser 协议前缀大小写不敏感（`VMESS://` 可识别）。
- `RateLimitRemaining` 改 Volatile 字段，跨线程可见。
- 特征库/已知仓库配置 JSON 损坏时回退为空，不再使整轮发现失败。
- SpeedTestConfig `GetBlock` 顶格注释不再结束块。
- AboutDialog logo 拷贝到内存流构造 Bitmap，流释放后仍可用。
- ExportDialog 导出/复制失败弹出可读错误框。
- ModernButton 暴露 UIA 无障碍（PushButton + DefaultAction），UI 自动化/读屏器可触发。
- loopback Webhook 绕过系统代理（`UseProxy=false`）。

### 其他

- 版本号统一到 `Directory.Build.props` 单一来源，User-Agent 由程序集版本派生。
- 移除调试堆栈日志、死代码（`touched`、`NextTopLevel`）；魔法数字集中为 `core/Limits.cs`。
- 快照合并逻辑重构（命名中间变量 + 步骤注释）；评分双轨口径在注释与说明文本中明确。
- `tests/http-smoke.mjs` 增加 `/api/health`、`/api/notifications` 覆盖（Docker 集成测试使用）。
- 文档：`docs/deep-analysis-and-optimization-plan.md`（P0–P3 进度）、`docs/remaining-improvements-executable-plan.md`（后续 20 项落地执行方案）。

## 更早版本

- v1.1.4 及更早版本的发布说明见 GitHub Releases 历史。
