# ProxyNodeHub 升级改造 · 执行前影响分析

> 生成时间：2026-12-08
> 性质：执行前深度校对记录。仅分析，未改动任何代码。
> 基线：GitHub `main`（commit `1ca6c6e`，2026-10-08，PR #1 merge 后）＝ 本地 `github_latest/`

---

## 一、背景与基线

当前存在两条分叉线：

| 线 | 状态 | 说明 |
|----|------|------|
| 本地旧单体 `ProxyNodeHub/` | 10/5 + 我做的 P0/P1 修复 | 36 个 .cs 单体，无 core/web/tests 拆分 |
| GitHub `github_latest/` | 10/8 拆分架构 | core(8) + src(24) + web + tests + Dockerfile |

**决策基线**：以 `github_latest` 为唯一改造对象，旧单体目录归档不再改。

---

## 二、执行方案概要（5 阶段）

| 阶段 | 内容 | 性质 |
|------|------|------|
| Phase 0 | 基线编译 + 测试确认 | 准备 |
| Phase 1 | 版本统一 net8.0 → net10.0 | 核心 |
| Phase 2 | 迁移本地 5 处 P0/P1 修复到 src/ | 核心 |
| Phase 3 | Docker 增强（多架构/GHCR/UID 参数化） | 增强 |
| Phase 4 | 版本号 + 文档 | 收尾 |
| Phase 5 | 全量测试 + 发布 | 验证 |

---

## 三、逐项影响评估

### Phase 1：版本统一（net8.0 → net10.0）

**改动清单**：

| 文件 | 改动 | 精确影响 |
|------|------|---------|
| `core/ProxyNodeHub.Core.csproj` | `net8.0` → `net10.0` | core 库本身 + 所有引用它的项目 |
| `src/ProxyNodeHub.csproj` | `net8.0-windows` → `net10.0-windows` | 桌面版 + 单文件发布 |
| `web/ProxyNodeHub.Web.csproj` | 不动（已是 net10.0） | 无 |
| `tests/ProxyNodeHub.Tests.csproj` | 不动（已是 net10.0） | 无 |
| `Dockerfile` | 不动（已是 .NET 10 Alpine） | 无 |

**🔴 硬约束（最重要的连锁点）**：

> `core` 和 `src` **必须同步升级**，不能只升一个。
>
> 原因：.NET 规则是「高版本可引用低版本，低版本不能引用高版本」。
> - 现状：src(net8.0-windows) 引用 core(net8.0) ✅
> - 若只把 core 升到 net10.0：src(net8.0) 引用 core(net10.0) ❌ **编译直接失败**
>
> 所以 Phase 1 的两个 csproj 改动是**原子操作**，必须一起提交、一起验证。

**其他影响判断**：

| 检查项 | 结论 | 依据 |
|--------|------|------|
| tests 引用 core | ✅ 无影响，反而更一致 | tests 已是 net10.0，core 升 net10.0 后「同版本引用」 |
| web 引用 core | ✅ 无影响 | web 已是 net10.0，同理 |
| YamlDotNet 18.1.0 | ⚠️ 低风险，需编译验证 | 该包目标 netstandard2.0，net10.0 可引用（向下兼容）；运行时兼容性理论成立，仍需 `dotnet build` + 测试确认 |
| WinForms net10 兼容性 | ⚠️ 低风险，需真机验证 | WinForms API 稳定，net8→net10 无已知 breaking；但必须真机跑一次确认 |
| 单文件自包含体积 | ⚠️ 可能变化（非功能问题） | .NET 10 运行时体积与 .NET 8 不同，README 里的「68MB」可能需更新 |
| `tests/Dockerfile` 的 `EnableWindowsTargeting` | ✅ 无影响 | 该开关与目标框架版本无关，升 net10 后仍需要（仍是 Windows 目标） |
| 本地构建环境 | ⚠️ 环境约束 | 本地 SDK 有 11.0（可编 net10.0 目标），但需确认 net10.0 targeting pack 可用；保险起见建议装 .NET 10 SDK |

---

### Phase 2：迁移本地 5 处修复到 src/

**核心原则**：`core/FeatureLibrary.cs` 和 `core/GitHubService.cs` 已被社区重写加固，**不要**把本地旧版修复叠上去。

| # | 修复 | 落点 | 迁移方式 | 连锁判断 |
|---|------|------|---------|---------|
| 1 | 删 `AutomaticDelay=5000` | `src/MainForm.cs:1185` | 照搬本地 diff（删一行） | ✅ 无（纯 UI 显示延迟） |
| 2 | Log Timer 预创建 | `src/MainForm.cs:84-95` 构造函数 + `Log()`(~2538) | 照搬本地 diff | ✅ 无（src 内部，GitHub 构造函数与本地修复前完全一致，已验证） |
| 3 | LogStore 加锁 | `src/LogStore.cs` | 照搬本地 diff | ✅ 无（文件与本地一模一样，已比对） |
| 4 | SetScalar 修正 | `src/SpeedTestConfig.cs:203-204` | 照搬本地 diff | ✅ 无（死代码 `cut` + `IndexOf('#')` 都在，位置一致） |
| 5 | `_github` 复用 | `src/MainForm.cs:71/2068` + `core/GitHubService.cs` | ⚠️ **需适配，不能照搬** | 见下方详解 |

**第 5 项（_github 复用）的适配分析（重点防误伤）**：

现状差异：

| | 本地（我改前） | GitHub core/ |
|---|---|---|
| GitHubService | 无 IDisposable，`_token` readonly | ✅ 已 `: IDisposable`，`_token` readonly，构造函数多了 `restrictPublicSources`/handler 参数 |
| 使用方式 | src 字段 `_github` 每次 new 不 Dispose | web 用 `using var github = new(...)`（正确）；src 仍每次 new 不 Dispose |

**关键发现**：core/GitHubService 的 `IDisposable` 是**给 web 的 `using var` 用的**，web 的用法（短生命周期 + using）是正确的；**桌面版 src 没跟上**（字段长期持有 + 每次 new 不 Dispose）。

**推荐方案**：给 core/GitHubService 加 `SetToken`（`_token` 去 readonly），src 改 `_github.SetToken(token)` 复用。

**连锁排查**：

| 检查项 | 结论 |
|--------|------|
| web 是否受影响 | ✅ **不影响**：web 3 处都是 `using var new GitHubService(token, ...)`，每次 new 传 token，从不调 SetToken；新增方法对 web 是「未使用的成员」，零影响 |
| `_token` 去 readonly | ✅ 安全：`HasToken => !IsNullOrEmpty(_token)` 读最新值；src 里 `_github.HasToken`（2249 行）在搜索开始后读，SetToken 在搜索前同步调用，无竞态 |
| `restrictPublicSources` | ✅ 不受影响：构造时确定，SetToken 不碰它 |
| `PublicMirrors` 冻结机制 | ✅ 不受影响：SetToken 不碰镜像列表 |
| 顺带收益 | 复用后 `CurrentProxy` 跨搜索保留，修掉「5 分钟代理缓存因每次 new 失效」的隐藏 bug |

**备选方案**（若不想改 core）：只在 src 里 `new` 之前 `_github.Dispose()`。缺点：仍无法复用连接池，且需处理 Dispose 时无进行中请求的时序。不推荐。

---

### Phase 3：Docker 增强

| 增强 | 影响 |
|------|------|
| 多架构构建（amd64+arm64） | 仅 CI/构建配置，不影响代码 |
| GHCR / Docker Hub 发布 | 仅 Actions Secret/变量，不影响代码 |
| UID 参数化 | 仅 Dockerfile 一行，不影响代码 |
| 数据卷权限（entrypoint chown） | 运行时行为，不影响代码逻辑 |

**连锁判断**：Phase 3 全部是构建/部署层，与 Phase 1/2 的代码改动**零交互**。

---

## 四、连锁问题排查（重点汇总）

```
Phase 1 版本统一
  └─ 🔴 硬约束：core 与 src 必须原子同步升级（否则 src 编译失败）
  └─ ⚠️ 低风险：YamlDotNet、WinForms 兼容性、自包含体积、构建环境

Phase 2 五处修复
  ├─ 1~4：纯 src 内部，零连锁（已比对落点与本地一致）
  └─ 5：core 加 SetToken → web 零影响（web 用 using var 不走 SetToken）
        → src 复用 → CurrentProxy 缓存 bug 顺带修复

Phase 3 Docker：与代码零交互

Phase 1 × Phase 2：版本统一在迁移修复之前完成，
        SetToken 等改动不受框架版本影响（纯逻辑方法）
```

**总体结论：方案无连锁冲突。唯一的「硬约束」是 core/src 同步升版本，唯一的「需真机/编译验证」是 WinForms net10 兼容性和 YamlDotNet。**

---

## 五、逻辑问题排查

| 排查项 | 结论 |
|--------|------|
| SetToken 的 Remove+Add 幂等性 | ✅ 幂等（Remove 不存在的 header 是 no-op，Add 覆盖） |
| SetToken 与构造函数 token 的交互 | ✅ 构造时 Add、SetToken 时 Remove+Add，语义一致 |
| Log Timer 预创建顺序 | ✅ 构造函数 `BuildUi()` 已创建 `_txtLog`，Timer 初始化放 `LoadLog()` 之后即可（与本地修复一致） |
| LogStore 锁无死锁 | ✅ 单锁、无嵌套、无 lock 内再调 lock 方法 |
| SetScalar 修正的边界 | ✅ 5 个 case 已验证（行尾注释/值内含#/空值/无注释/引号内#） |
| 数据文件兼容 | ✅ features.json/settings.json/known_repos.json 模型未变，升级不迁移数据 |

---

## 六、其他潜在问题

1. **版本号停滞**：`src/ProxyNodeHub.csproj` 的 `<Version>0.0.1</Version>` 未反映现状，Phase 4 应升级。
2. **自定义特征码未接线**：社区文档（web-parity.md:40、review:35/60）已确认 `CustomFeatureLibrary` 未接发现核心，原版如此，本次不处理（不在改造范围）。
3. **桌面版与 Web 版能力差异**：web-parity-review.md 已诚实记录 17+ 项差异，改造不追求「逐字等价」，以文档为准。
4. **浅克隆限制**：`github_latest` 是 `--depth 1`，只有 1 条 commit；执行改造前建议 `git fetch --unshallow` 获取完整历史，便于回滚和追溯。

---

## 七、风险与回滚

| 风险 | 等级 | 应对 |
|------|------|------|
| WinForms net10 真机不兼容 | 低 | Phase 1 后立即真机验证，失败回退方案 A（统一 net8.0） |
| YamlDotNet net10 运行时报错 | 低 | 编译 + 测试验证，失败则升级 YamlDotNet 版本 |
| 迁移 diff 冲突 | 低 | 每处修复单独 commit，逐个解决 |
| 构建环境缺 targeting pack | 中 | 先装 .NET 10 SDK，或确认 SDK 11 带 net10 pack |
| Docker arm64 失败 | 低 | 先发 amd64，arm64 单独验证 |

**回滚策略**：改造前 `git tag before-upgrade`；每个 Phase 单独 commit，任何阶段失败可 `git revert` 该阶段。

---

## 八、最终结论

1. **方案可以执行**：无连锁冲突，无数据迁移风险，改动集中且可回滚。
2. **两个必须记住的约束**：
   - 🔴 core 与 src 必须**原子同步**升 net10.0；
   - ⚠️ 执行前先确认构建环境有 net10.0 targeting pack（建议装 .NET 10 SDK）。
3. **一个「不要做」**：不要把本地旧版 FeatureLibrary/GitHubService 修复叠到 core——core 已是加固版。
4. **一个「要适配」**：`_github` 复用不能照搬本地 diff，要按 core/GitHubService 的 IDisposable 版结构加 SetToken。
5. **Phase 1/2 无连锁、Phase 3 与代码零交互**，可按顺序执行，每阶段独立验证。

---

*本文档为执行前分析记录，随改造过程应持续更新（尤其 Phase 1 真机验证结果、YamlDotNet 兼容性结论）。*

---

## 九、执行记录（2026-12-08）

### Phase 1 完成 ✅（commit `fe3c25b`）

- core/src 原子同步升 `net10.0`，web/tests 本就 net10.0，**四项目统一 net10.0**。
- 版本统一触发 .NET 10 WinForms 新分析器 **WFO1000**（6 个自定义属性缺设计器序列化配置），已用 `[DesignerSerializationVisibility(Hidden)]` 正确修复（非抑制）。
- 编译：**0 警告 0 错误**，EXITCODE=0。
- 环境结论：本地 SDK 11 能编 net10.0（自带 targeting pack），无需单独装 SDK 10。

### Phase 2 完成 ✅（commit `2b2dff6`）

- 迁移 5 处修复到 src/：LogStore 加锁、SetScalar 修正、AutomaticDelay 删除、Log Timer 预创建、`_github` 复用（core 加 `SetToken` + `_token` 去 readonly，适配 IDisposable 版结构）。
- 测试套件 **6 组全部通过**（EXITCODE=0）：Core 回归、Web 状态/调度、subs-check 回环、连接加密/重启、发现批处理、Checker YAML 保留。

### Phase 4 部分完成 ✅

- 版本号 `0.0.1` → `1.0.0`（`src/ProxyNodeHub.csproj`）。
- 编译：0 警告 0 错误。

### 对 Docker 判断的修正

执行中核查 `.github/workflows/build.yml` 发现：**Docker Hub 发布逻辑已由社区写好**（第 99-121 行，含 login/tag/push、SHA+latest 双标签），只差用户在 GitHub 配 `DOCKERHUB_USERNAME`（variable）和 `DOCKERHUB_TOKEN`（secret）。**真正缺的只有 arm64 多架构**（当前仅 `--platform linux/amd64`），对"x86 服务器跑 Web 管理台"的受众而言非必需。

### 剩余待办（需用户决策/操作）

1. **真机验证**：Phase 1 的 WinForms net10 兼容性需桌面版真机跑一次（编译通过 ≠ 运行时无问题）。
2. **Docker Hub Secret**：用户在 GitHub 仓库 Settings 配 `DOCKERHUB_USERNAME` + `DOCKERHUB_TOKEN`。
3. **arm64 多架构**（可选）：改 build.yml 用 buildx，受众若无需 ARM 可跳过。
4. **push + Release**：本分支 `upgrade/merge-and-docker` 需推回 GitHub、开 PR 合并、打 tag 发 Release。
