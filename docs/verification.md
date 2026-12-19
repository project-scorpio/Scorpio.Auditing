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
| AppVeyor PR 默认入口模拟（`APPVEYOR=True`、分支 `dev`、PR 123、非 tag，`--openCoverage=false`） | 退出 0；Clean → Sonar（无令牌回退）→ Build → Test → ReportGenerator → Default；0 warning / 0 error，19 个测试通过；Core 的构建输出全在 `bin/Release`，没有 Core `bin/Debug` 输出；`artifacts/` 没有包 |
| AppVeyor tag 的 `--target=Package --configuration=Release --openCoverage=false` 模拟（分支 `main`、`APPVEYOR_REPO_TAG=true`、build 99） | 退出 0；Clean → Sonar（回退 Build/Test）→ Package；0 warning / 0 error，19 个测试通过；生成四个最终预览包（见下） |
| 隔离包模式还原、构建、测试、打包 | 在源码副本中设 `UseLocalProjectReferences=false`，仅用本地 feed 中已有的 `Scorpio 0.1.5`、`Scorpio.Utilities 0.1.5`、旧 `Scorpio.Auditing 0.1.5-preview.1` 与空的新 NuGet 缓存：还原、Release 构建、两个测试项目、两个源码项目 `dotnet pack --no-build` 全部成功；0 warning / 0 error，10 + 9 个测试通过；还原缓存确认使用的是 NuGet 包，本次新包没有在还原前被消费 |
| 独立本地包安装 smoke（迁移基线） | 在仓库外独立样例工程中用本地 `artifacts/` 与 Core 的本地 0.1.5 feed 还原两个包，`dotnet run` 输出 `PACKAGE_SMOKE_OK`；确认解析到 `AuditingManager`、`SimpleLogAuditingStore`、`JsonAuditSerializer` |
| `Publish` 本地目录源模拟 | 在最终代码上设置 AppVeyor tag 环境与测试用 `NUGET_API_KEY`、把 `NUGET_SOURCE`/`NUGET_SYMBOL_SOURCE` 指向临时目录后运行 `Publish`，退出 0；两个 `.nupkg` 与两个 `.snupkg` 的四次推送命令都执行，目录源中最终有 2 个 `.nupkg`（目录源不保留 `.snupkg`）；日志未出现测试密钥；未连接真实外部源 |

tag 模拟生成的最终包位于 `artifacts/`：`Scorpio.Auditing.0.1.5-preview.1.nupkg`、`Scorpio.Auditing.0.1.5-preview.1.snupkg`、`Scorpio.Auditing.AspNetCore.0.1.0-preview.1.nupkg`、`Scorpio.Auditing.AspNetCore.0.1.0-preview.1.snupkg`。解包核对 nuspec：核心包依赖 `Scorpio 0.1.5`（以及 `Microsoft.Extensions.*` 3.1.31、`System.Text.Json` 8.0.5），ASP.NET Core 包依赖同一构建的 `Scorpio.Auditing 0.1.5-preview.1`；两包都包含 `README.md` 与对应 `lib/` 资产，核心包有 `netstandard2.0`、`net10.0`，Web 包有 `net10.0`。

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

## 未执行 / 发布前仍应做

- 只验证了本地目录源模拟 `Publish`，未上传 nuget.org、MyGet 或团队其他真实源；本地目录源不保留 `.snupkg`，真实符号包服务的发布结果仍需在实际发布时确认。也没有验证真实 API Key 的权限、重复包冲突、回滚或发布后的公共源安装与升级链路。
- 未执行真实的 AppVeyor 云端构建与真实 `SONAR_TOKEN` 的 SonarCloud 扫描；PR、tag、每日版本行为均由本机环境变量模拟，真实质量门禁、网络和凭据仍需首次云端运行确认。`build.sh` 未在 Bash 中实跑，Windows PowerShell 5.1 下已执行；`dotnet` 的隔离包模式验证在临时副本完成，不改变完整工作区默认的项目模式。
- 独立本地包安装 smoke 只验证包引用、还原、运行与核心服务解析，不等于发布后完整功能、升级兼容或所有目标框架的安装验证。
- 未做性能基准、长时间压力、进程崩溃、真实数据库/消息队列存储、生产日志系统脱敏审查。
- 未执行旧应用自动迁移脚本；迁移为显式重设计，见 [从旧版迁移](migration-from-legacy.md)。
- 未在全部操作系统/CPU 架构或全部 Scorpio.Aspect 适配器上运行；当前证据限于上表与 smoke。
