# 验证记录

记录日期：2026-12-19（Asia/Shanghai）。当前版本 `0.1.5-preview.1`。以下是本次迁移在开发机执行的验证事实，不替代目标生产环境的负载、故障注入与隐私评审。

## 环境

- .NET SDK：10.0.103 与 11.0.100 可用；项目 `netstandard2.0;net10.0`（测试与现代目标运行于 `net10.0`）。
- 依赖：本次使用本地构建的 `Scorpio` 0.1.5 与 `Scorpio.Utilities` 0.1.5；nuget.org 当前最新公开版为 0.1.2，0.1.5 尚未公开发布，因此本地预览包还原需要把 Core 的这两个本地包一并加入 feed。ASP.NET Core 使用 `Microsoft.AspNetCore.App` 框架引用。
- 真实代理 smoke 使用本机同级 `Scorpio.Aspect` 源码中的 `Scorpio.AspectCore`（AspectCore 适配）配合本仓库核心源码；这是仓库外验证，不把本地兄弟目录路径提交到产品依赖。NuGet 上仅查过旧版 `Scorpio.AspectCore` 0.1.2，不能据此宣称全部发布版本兼容。

## 构建与测试

| 检查 | 结果 |
| --- | --- |
| `dotnet build Scorpio.Auditing.sln -c Release` | 通过，0 error，0 warning（包含核心两个 TFM、Web 适配和两个测试项目） |
| `dotnet test test/Scorpio.Auditing.Tests/Scorpio.Auditing.Tests.csproj -c Release --no-build -f net10.0` | 10 个测试通过，0 失败 |
| `dotnet test test/Scorpio.Auditing.AspNetCore.Tests/Scorpio.Auditing.AspNetCore.Tests.csproj -c Release --no-build -f net10.0` | 9 个测试通过，0 失败；使用真实 ASP.NET Core TestServer |
| 打包 | `dotnet pack` 已生成 `Scorpio.Auditing` 与 `Scorpio.Auditing.AspNetCore` 的 `.nupkg` 和 `.snupkg` 到本地 `artifacts/`（未发布到 nuget.org） |
| 独立本地包安装 smoke | 在仓库外独立样例工程中用本地 `artifacts/` 与 Core 的本地 0.1.5 feed 还原两个包，`dotnet run` 输出 `PACKAGE_SMOKE_OK`；确认解析到 `AuditingManager`、`SimpleLogAuditingStore`、`JsonAuditSerializer` |

测试覆盖的核心行为包括：选项默认值、标记/属性判定、JSON 序列化与脱敏、参数长度/循环/忽略类型、作用域管理、并发与重复保存、失败与取消、贡献者、默认日志存储、拦截器同步/异步/异常/上限；Web 覆盖已认证与匿名、动作过滤器与 Razor Pages、当前用户跨 `await`、MVC 已处理异常、中间件未处理异常、存储失败不影响响应、客户端取消不取消保存、无动作不调用存储等。

## 真实代理（AspectCore）smoke

在仓库外临时宿主中通过 `Bootstrapper.Create<SmokeModule>(o => o.UseAspectCore())` 实际生成代理并调用，运行结果：

- `AuditedGreeter` 被 AspectCore 代理为 `AspectCore.DynamicGenerated.AuditedGreeter`，`UnProxy()` 还原为业务类型。
- 异步 `GreetAsync("Alice", "topsecret")`：产生 1 个动作，实现类型名为 `SmokeApp.AuditedGreeter`，方法名 `GreetAsync`，耗时仅包住调用；参数 JSON 为 `{"name":"Alice","password":"[REDACTED]"}`；`SaveAsync` 返回 `Saved`，存储只调用一次。
- `FailAsync()` 抛出 `InvalidOperationException("boom")`：调用方收到原业务异常；记录动作和异常快照，异常类型与消息正确；配置 `IncludeStackTrace=true` 时堆栈存在。
- 同步 `GreetSync("Bob")` 经真实代理也产生 action，参数为 `{"name":"Bob"}`，保存成功。
- 输出含 `REAL_ASPECTCORE_SMOKE_OK`。

注意：`Scorpio.Auditing` 不打包或实现动态代理；真实代理的可用性取决于宿主接入的 Scorpio.Aspect 适配。该 smoke 使用本地 AspectCore 适配源码，未宣称 Castle/Autofac 适配已经验证，也未执行本地包在独立样例宿主的完整请求链路测试或全矩阵安装测试。

## 未执行 / 发布前仍应做

- 未执行 `Publish`，未上传 nuget.org/其他源；独立本地包安装 smoke 只验证包引用、还原、运行与核心服务解析，不等于发布后完整功能、升级兼容或所有目标框架的安装验证。
- 未做性能基准、长时间压力、进程崩溃、真实数据库/消息队列存储、生产日志系统脱敏审查。
- 未执行旧应用自动迁移脚本；迁移为显式重设计，见 [从旧版迁移](migration-from-legacy.md)。
- 未在全部操作系统/CPU 架构或全部 Scorpio.Aspect 适配器上运行；当前证据限于上表与 smoke。
