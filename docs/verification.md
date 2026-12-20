# 验证记录

记录日期：2026-12-19（Asia/Shanghai）。当前版本 `0.1.5-preview.1`。以下是本次迁移在开发机执行的验证事实，不替代目标生产环境的负载、故障注入与隐私评审。

## 环境

- .NET SDK：系统 `dotnet --version` 为 11.0.100，已安装 10.0.103 与 11.0.100；仓库本地 `.dotnet/dotnet.exe --version` 为 10.0.100。`build.config` 的 `DOTNET_VERSION=10.0.100` 是最低版本，当前系统 SDK 已满足，脚本沿用它；在只装有更低版本的干净机器上，脚本会安装该版本到 `.dotnet/`。项目目标为 `netstandard2.0;net10.0`（测试与现代目标运行于 `net10.0`）。
- 依赖：本次使用本地构建的 `Scorpio` 0.1.5 与 `Scorpio.Utilities` 0.1.5；nuget.org 当前最新公开版为 0.1.2，0.1.5 尚未公开发布，因此本地预览包还原需要把 Core 的这两个本地包一并加入 feed。ASP.NET Core 使用 `Microsoft.AspNetCore.App` 框架引用。
- 真实代理 smoke 使用本机同级 `Scorpio.Aspect` 源码中的 `Scorpio.AspectCore`（AspectCore 适配）配合本仓库核心源码；这是仓库外验证，不把本地兄弟目录路径提交到产品依赖。NuGet 上仅查过旧版 `Scorpio.AspectCore` 0.1.2，不能据此宣称全部发布版本兼容。

## 构建与测试

| 检查 | 结果 |
| --- | --- |
| 最终代码的本地默认入口 `./build.ps1 --openCoverage=false` | 退出 0；目标 Clean → Build → Test → ReportGenerator，0 warning / 0 error；核心 10 个、ASP.NET Core 9 个测试通过；生成 `.coverreports/index.html`，本地没有打包或发布 |
| GitHub Actions 上下文矩阵（直接加载 Cake 的 `BuildEnvironment` 探测 local / push main / push dev / tag / PR / workflow_dispatch dev / 非法 run number，以及 AppVeyor 兼容分支） | 本地 `IsLocalBuild=True`、配置 Debug、不发布；`push main` 为 CI、Release、非 PR、非发布；`push dev` 与在 `dev` 手动触发为每日构建且允许发布；tag 为 Release 构建且允许发布；PR 到 `dev` 得到 `IsPullRequest=True`、`PullRequestKey=123`、`Branch=feature/x`、`BaseBranch=dev`、不发布；缺少或非正整数 `GITHUB_RUN_NUMBER` 时报 `GITHUB_RUN_NUMBER must be a positive integer when running on GitHub Actions.`；AppVeyor 兼容分支仍得到 CI / Release / `dev` 每日构建（build 99） |
| GitHub Actions `push main` 默认入口模拟（`GITHUB_ACTIONS=true`、`GITHUB_EVENT_NAME=push`、`GITHUB_REF=refs/heads/main`、run 128，无令牌/密钥） | 退出 0；Clean → Sonar（无令牌回退）→ Build → Test → ReportGenerator；0 warning / 0 error，19 个测试通过；`artifacts/` 没有包，未发布 |
| GitHub Actions `push dev` 默认入口模拟（ref `refs/heads/dev`、run 128，无 `SONAR_TOKEN`，测试用 `NUGET_API_KEY` 指向临时本地目录源） | 退出 0；Sonar 无令牌回退 Build/Test → ReportGenerator → Package → Publish；0 warning / 0 error，19 个测试通过；生成并推送 `Scorpio.Auditing 0.1.5-preview.1-dev.128`、`Scorpio.Auditing.AspNetCore 0.1.0-preview.1-dev.128`；`artifacts/` 有四个包；本地目录源最终有 2 个 `.nupkg`（目录源不保留 `.snupkg`），日志未出现测试密钥 |
| GitHub Actions tag 默认入口模拟（`GITHUB_REF=refs/tags/v0.1.5`、run 129、temp 本地目录源） | 退出 0；Sonar 回退 → Package → Publish；0 warning / 0 error，19 个测试通过；生成并推送四个最终预览包（见下）；本地目录源有 2 个 `.nupkg` |
| 真实 GitHub Actions `push main`，首轮迁移提交 `9ae3084`，[run 50478658415](https://github.com/project-scorpio/Scorpio.Auditing/actions/runs/50478658415) | 云端 `windows-latest` 全 job 成功（约 2m35s）；所有步骤通过。当时使用 `actions/*@v4`，出现 Node.js 20 弃用注解（被强制运行在 Node.js 24），随后将 action 升级到当前主版本 |
| 真实 GitHub Actions `push main`，当前提交 `843133f`，[run 50479043013](https://github.com/project-scorpio/Scorpio.Auditing/actions/runs/50479043013) | 云端 `windows-latest` 全 job 成功（约 2m47s），checkout v7 / setup-dotnet v6 / upload-artifact v7 正常且 Node.js 20 弃用注解已消失。本仓库项目与测试构建 0 warning / 0 error；未改动的 `Scorpio.Core` 首次编译有两个目标各一次 `CS1574`（`ExtensibleOptionsExtensions.cs(26,30)` 的 XML cref 无法解析），不属于本次代码。10 + 9 个测试通过。当时未配置可用于该运行的 Actions secrets：日志中 `SONAR_TOKEN`、`NUGET_API_KEY` 为空，Sonar 明确跳过扫描，未生成或上传包（包上传步骤报告无文件并按配置忽略）；成功上传测试与覆盖率 artifact `test-results-2-1`（1,240,222 bytes） |
| 真实 GitHub Actions 手动触发 `main`，[run 50485598635](https://github.com/project-scorpio/Scorpio.Auditing/actions/runs/50485598635)（attempt 1 → 2） | attempt 1 在真实 `SONAR_TOKEN` 生效、项目绑定 `BOUND` 后因 SonarCloud 的 Automatic Analysis 与 CI 扫描冲突而在 SonarScanner end 失败（测试已 10 + 9 通过）。关闭自动分析后重跑 attempt 2 全 job 成功（约 4 分钟）：本仓库代码构建 0 warning / 0 error、10 + 9 测试通过，Sonar 输出 `ANALYSIS SUCCESSFUL`、`Post-processing succeeded` 并上传到 [SonarCloud main 分支](https://sonarcloud.io/dashboard?id=project-scorpio_Scorpio.Auditing&branch=main)，上传 `test-results-4-2` artifact（1,240,151 bytes）；`main` 不打包/不发布。随后查询 SonarCloud 质量门禁为 `ERROR`：`new_coverage` 实际 `14.7%`（要求 ≥ `80%`）、`new_security_rating` 实际 `4`（要求 ≤ `1`）；其余条件通过。唯一未解决 `VULNERABILITY` 为 `Scorpio.Core/src/Scorpio.Utilities/System/StringExtensions.cs:421` 的 `csharpsquid:S4790`（Use a stronger hashing algorithm），来自未改动的 Core `v0.1.5`；日志另有 SCM provider autodetection 警告 |
| 隔离包模式还原、构建、测试、打包 | 在源码副本中设 `UseLocalProjectReferences=false`，仅用本地 feed 中已有的 `Scorpio 0.1.5`、`Scorpio.Utilities 0.1.5`、旧 `Scorpio.Auditing 0.1.5-preview.1` 与空的新 NuGet 缓存：还原、Release 构建、两个测试项目、两个源码项目 `dotnet pack --no-build` 全部成功；0 warning / 0 error，10 + 9 个测试通过；还原缓存确认使用的是 NuGet 包，本次新包没有在还原前被消费 |
| 独立本地包安装 smoke（迁移基线） | 在仓库外独立样例工程中用本地 `artifacts/` 与 Core 的本地 0.1.5 feed 还原两个包，`dotnet run` 输出 `PACKAGE_SMOKE_OK`；确认解析到 `AuditingManager`、`SimpleLogAuditingStore`、`JsonAuditSerializer` |

tag 模拟生成的最终包（当时位于 `artifacts/`）：`Scorpio.Auditing.0.1.5-preview.1.nupkg`、`Scorpio.Auditing.0.1.5-preview.1.snupkg`、`Scorpio.Auditing.AspNetCore.0.1.0-preview.1.nupkg`、`Scorpio.Auditing.AspNetCore.0.1.0-preview.1.snupkg`。此前已在最终版本的等价管线上解包核对 nuspec：核心包依赖 `Scorpio 0.1.5`（以及 `Microsoft.Extensions.*` 3.1.31、`System.Text.Json` 8.0.5），ASP.NET Core 包依赖同一构建的 `Scorpio.Auditing 0.1.5-preview.1`；两包都包含 `README.md` 与对应 `lib/` 资产，核心包有 `netstandard2.0`、`net10.0`，Web 包有 `net10.0`。

说明：直接执行 `dotnet build Scorpio.Auditing.sln -c Release` 也能以 0 warning / 0 error 通过，但本次发现它会把同级 Core 项目引用编译到 `bin/Debug`。因此最终 Cake `Build` 改为依次调用 `src/**/*.csproj`、`test/**/*.csproj` 的项目构建；修复后 PR 与 tag 模拟日志中 Core 只输出到 `bin/Release`。另外，本地或 PR 上显式传 `--target=Package` 会让 Cake 报 `Could not reach target 'Package' since it was skipped due to a criteria.` 并以非零状态退出；默认入口只是不进入被跳过的目标，构建仍成功，这是预期行为。

测试覆盖的核心行为包括：选项默认值、标记/属性判定、JSON 序列化与脱敏、参数长度/循环/忽略类型、作用域管理、并发与重复保存、失败与取消、贡献者、默认日志存储、拦截器同步/异步/异常/上限；Web 覆盖已认证与匿名、动作过滤器与 Razor Pages、当前用户跨 `await`、MVC 已处理异常、中间件未处理异常、存储失败不影响响应、客户端取消不取消保存、无动作不调用存储等。

## 真实代理（AspectCore）smoke

在仓库外临时宿主中通过 `Bootstrapper.Create<SmokeModule>(o => o.UseAspectCore())` 实际生成代理并调用，运行结果（此 smoke 验证的是迁移后的审计核心与代理集成；最终流水线改动不涉及审计核心代码）：

- `AuditedGreeter` 被 AspectCore 代理为 `AspectCore.DynamicGenerated.AuditedGreeter`，`UnProxy()` 还原为业务类型。
- 异步 `GreetAsync("Alice", "topsecret")`：产生 1 个动作，实现类型名为 `SmokeApp.AuditedGreeter`，方法名 `GreetAsync`，耗时仅包住调用；参数 JSON 为 `{"name":"Alice","password":"[REDACTED]"}`；`SaveAsync` 返回 `Saved`，存储只调用一次。
- `FailAsync()` 抛出 `InvalidOperationException("boom")`：调用方收到原业务异常；记录动作和异常快照，异常类型与消息正确；配置 `IncludeStackTrace=true` 时堆栈存在。
- 同步 `GreetSync("Bob")` 经真实代理也产生 action，参数为 `{"name":"Bob"}`，保存成功。
- 输出含 `REAL_ASPECTCORE_SMOKE_OK`。

注意：`Scorpio.Auditing` 不打包或实现动态代理；真实代理的可用性取决于宿主接入的 Scorpio.Aspect 适配。该 smoke 使用本地 AspectCore 适配源码，未宣称 Castle/Autofac 适配已经验证，也未执行本地包在独立样例宿主的完整请求链路测试或全矩阵安装测试。

## 2026-12-20：覆盖率口径、边界测试与 SonarCloud

- **原问题**：CI 会把 `Scorpio.Core` `v0.1.5` 检出到 `D:\a\Scorpio.Auditing\Scorpio.Core` 做项目引用。SonarScanner 的根目录是父目录，原 `coverlet.runsettings`、ReportGenerator 与 Sonar 范围因而把兄弟 Core 源码和 `build.ps1` 也计入。旧报告的新代码覆盖率 `14.7%` 与安全评级 `D` 主要来自外部 Core，而非 Auditing 的发布逻辑；旧记录保留为历史。
- **统计范围修正**（提交 `cc7888a`）：`coverlet.runsettings` 正向包含 Auditing 两个产品程序集并排除同级 Core/测试；ReportGenerator 正向过滤两个自有程序集；Sonar `exclusions` 排除 `**/Scorpio.Core/**` 等构建目录，`sonar.coverage.exclusions` 排除 PowerShell/Bash/CMD 构建脚本；仅非 `main` 分支附加 `sonar.branch.name`。
- **补充真实边界测试**（同一提交，新增 `test/Scorpio.Auditing.Tests/CoreAuditingEdgeTests.cs`）：只针对自身未覆盖行为，覆盖属性解析（基类/接口/属性继承与覆盖、忽略、重复、类型不匹配、不可变特性）、脱敏器边界、参数/返回值脱敏、执行后审计（成功/异常/空参数/null、同步/异步、泛型/非泛型、异常重新抛出）、存储失败与开关、作用域/嵌套/跨异步上下文、注册与拦截器边界。未改产品代码语义、未改外部 Core 源码，也未用排除业务代码的方式虚增覆盖率。
- **本地验证（口径修正阶段，历史）**：修改后运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 --openCoverage=false` 退出 0，所有测试通过；新的 HTML 报告只包含 2 个产品程序集，共 20 个类/文件参与统计。行覆盖 `727/831 = 87.4%`（未覆盖 104 行），分支覆盖 `352/428 = 82.2%`，达到 Sonar way 的 `≥ 80%` 行覆盖线。老记录中的 19 个测试和 63.3% 左右含 Core/基础设施口径为修正前历史。这是补强测试前的基线，最新结果见下节。
- **真实 CI 与 SonarCloud（补测前，历史）**：修复代码提交 `cc7888a` 在真实 `windows-latest` 上完整成功，`ANALYSIS SUCCESSFUL`。补充文档后的提交 `38c82eb` 于 2026-12-20T13:58:27Z 重扫，指标与门禁相同。SonarCloud `project-scorpio_Scorpio.Auditing` 的 `main` 分支（项目主分支）质量门禁 `OK`：`new_coverage=85.5%`（阈值 ≥80%）、`new_duplicated_lines_density=1.2%`、新代码可靠性/安全性/可维护性评级均为 `A`、新代码安全热点复审 `100%`。整体 `coverage=85.5%`、`line_coverage=87.2%`、`branch_coverage=83.2%`、`ncloc=1917`；`bugs=0`、`vulnerabilities=0`，有 76 个代码异味，重复行密度 `1.9%`。此前的 Core `StringExtensions.cs` 漏洞与覆盖率归因已不再计入本项目报告。SonarCloud 与 ReportGenerator 对可执行行的统计不同，因此 Sonar 的行覆盖率 `87.2%` 与本机报告行覆盖率 `87.4%` 并非同一口径，两者均只统计 Auditing 自身源码。补强测试后的最新结果见下节。
- **剩余边界**：仍不从 nuget.org 发布；`build.sh` 未在 Bash 实跑；非 Windows runner、真实发布源与发布后独立宿主全矩阵仍未验证。这些与本次覆盖率口径修复相互独立。

### 2026-12-20 晚：提升 Auditing 自身真实覆盖率

在口径已经正确的前提下，继续补有意义的行为测试，提高真实覆盖率，而不是降低阈值或排除产品代码。

- **模块注册与运行时容错**（提交 `0bbf922`）：补充 `AuditingModule`/`AuditingConventionalRegistrar` 的真实注册链与类型判定、参数准备失败与作用域拒绝写入时的告警路径、Razor Pages 空钩子、MVC 与 Razor Pages 服务注册及选项配置、作用域清空与 Ambient handle 清理、Resolver 未匹配接口时的回退、Collector 单参数脱敏异常，以及 Sanitizer 的空选项等边界。共 42 个测试通过；真实 CI [run 50639251512](https://github.com/project-scorpio/Scorpio.Auditing/actions/runs/50639251512) 成功，SonarCloud 质量门禁 `OK`，整体 `coverage=92.9%`、`line_coverage=97.0%`、`branch_coverage=87.6%`。
- **契约与防御分支**（提交 `9f07834`）：继续补齐构造函数空依赖契约、作用域 `null` 句柄、选项值为空时的默认配置、`MaxActionsPerScope=0`、Collector 缺参数/无序列化器、值类型脱敏、JSON `null`、Resolver 私有辅助方法的空输入，以及 ASP.NET Core 组件构造与过滤器参数回退。测试总数为 52（Core 36、AspNetCore 16）。
- **最新本地验证**：正式运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 --openCoverage=false` 退出 0，0 warning / 0 error，52 个测试通过，HTML 报告只包含 Auditing 的两个产品程序集。合并两个测试项目的 OpenCover 结果后，行覆盖从基线 `727/831 = 87.4%` 提升到 `811/831 = 97.59%`（未覆盖 20 行），分支覆盖从 `352/428 = 82.2%` 提升到 `412/428 = 96.26%`。剩余行集中在 `AuditingFilterHelpers` 的 `UnProxy` 异常兜底与结束括号、`AuditingManager.ResolveApplicationName` 的入口程序集回退，以及 `AuditedAttributeResolver` 的反射异常兜底；未覆盖分支还包括部分空合并的回退侧和防御性 `catch`。这些不是正常业务路径，未通过放宽门禁或扩大排除规则来隐藏。
- **最新真实 CI 与 SonarCloud**：提交 `9f07834e4cac8294d9ff34e35d4e6e180489f542` 的 [run 50640151847](https://github.com/project-scorpio/Scorpio.Auditing/actions/runs/50640151847) 在真实 `windows-latest` / .NET 10 上成功完成（2026-12-20T14:53:34Z–14:57:21Z）。`project-scorpio_Scorpio.Auditing` 的 `main` 分支质量门禁 `OK`：`new_coverage=97.2%`（阈值 ≥80%）、`new_duplicated_lines_density=1.0%`（阈值 ≤3%）、`new_reliability_rating=1`、`new_security_rating=1`、`new_maintainability_rating=1`、`new_security_hotspots_reviewed=100%`。整体 `coverage=97.2%`、`line_coverage=97.3%`、`branch_coverage=97.0%`、`lines_to_cover=562`、`uncovered_lines=15`、`conditions_to_cover=428`、`uncovered_conditions=13`、`ncloc=1917`；`bugs=0`、`vulnerabilities=0`、`code_smells=96`。与口径修正后的基线相比，SonarCloud 整体覆盖率由 `85.5%` 提升到 `97.2%`，行/分支由 `87.2%/83.2%` 提升到 `97.3%/97.0%`。代码异味计数因新增测试代码上升，但不阻断质量门禁；本地与 Sonar 的少量口径差异仍属正常。

## 未执行 / 发布前仍应做

- 只验证了本地目录源模拟 `Publish`，未上传 nuget.org、MyGet 或团队其他真实源；本地目录源不保留 `.snupkg`，真实符号包服务的发布结果仍需在实际发布时确认。也没有验证真实 API Key 的权限、重复包冲突、回滚或发布后的公共源安装与升级链路。
- 真实 GitHub Actions 的 `main` 构建与手动触发已成功运行，`SONAR_TOKEN` 的 SonarCloud CI 扫描已上传分析结果；2026-12-20 范围修复后 Quality Gate 已为 `OK`（见上节）。真实 `NUGET_API_KEY` / `NUGET_SOURCE` 发布，以及云端 PR、`dev`、`v*` tag 的触发矩阵仍未执行，发布路径仅由本机环境变量与临时本地目录源模拟。上线前仍需确认真实 NuGet 凭据权限与外部源。`build.sh` 未在 Bash 中实跑，Windows PowerShell 5.1 下已执行；`dotnet` 的隔离包模式验证在临时副本完成，不改变完整工作区默认的项目模式。
- 独立本地包安装 smoke 只验证包引用、还原、运行与核心服务解析，不等于发布后完整功能、升级兼容或所有目标框架的安装验证。
- 未做性能基准、长时间压力、进程崩溃、真实数据库/消息队列存储、生产日志系统脱敏审查。
- 未执行旧应用自动迁移脚本；迁移为显式重设计，见 [从旧版迁移](migration-from-legacy.md)。
- 未在全部操作系统/CPU 架构或全部 Scorpio.Aspect 适配器上运行；当前证据限于上表与 smoke。
