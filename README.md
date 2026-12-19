# Scorpio.Auditing

[![CI](https://github.com/project-scorpio/Scorpio.Auditing/actions/workflows/ci.yml/badge.svg)](https://github.com/project-scorpio/Scorpio.Auditing/actions/workflows/ci.yml)

[Scorpio.Core](https://github.com/project-scorpio/Scorpio.Core) 的按需审计组件：在显式审计作用域内记录经代理的标记方法调用，或在 ASP.NET Core 请求边界记录 MVC / Razor Pages 动作，再由应用提供的 `IAuditingStore` 决定如何保存记录。

当前为迁移后的预览版本：核心包 **`0.1.5-preview.1`**、ASP.NET Core 包 **`0.1.0-preview.1`**（两个包独立版本管理）。这是相对旧 `Scorpio.Auditing` 0.1.2 的有意破坏性重设计，不提供旧 API 或旧存储格式的二进制兼容。完整变化见 [从旧版迁移](docs/migration-from-legacy.md)。

## 包

| 包 | 目标框架 | 作用 |
| --- | --- | --- |
| `Scorpio.Auditing` | `netstandard2.0;net10.0` | 作用域、模型、选项、拦截器、序列化与存储扩展点；依赖 `Scorpio` 0.1.5，不引用 ASP.NET Core 或任何代理适配器 |
| `Scorpio.Auditing.AspNetCore` | `net10.0` | HTTP 审计中间件、MVC 与 Razor Pages 过滤器、`HttpContext.User` 适配 |

`Scorpio.Auditing` 只定义 AOP 拦截器和约定注册器，**不自带动态代理实现**。要让 `[Audited]` 的类方法自动记录，宿主需接入可用的 Scorpio.Aspect 适配（例如 `options.UseAspectCore()`）并让调用经过代理。ASP.NET Core 包的动作过滤器与中间件不依赖动态代理。

## 快速开始：核心包

先在宿主启动模块中依赖 `AuditingModule`，配置选项并注册一个真正保存记录的 `IAuditingStore`：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Scorpio;
using Scorpio.Auditing;
using Scorpio.Modularity;

[DependsOn(typeof(AuditingModule))]
public sealed class AppModule : ScorpioModule
{
    public override void ConfigureServices(ConfigureServicesContext context)
    {
        context.Services.AddOptions<AuditingOptions>().Configure(options =>
        {
            options.ApplicationName = "Orders";
            options.CaptureParameters = false; // 默认值；确认隐私风险后才考虑开启
        });

        // 默认的 SimpleLogAuditingStore 只写日志、不保证持久化；注册自定义存储覆盖它。
        context.Services.AddSingleton<IAuditingStore, MyAuditStore>();
    }
}
```

将带 `[Audited]` 的 public virtual 方法注册为 Scorpio 约定服务：

```csharp
using Scorpio.Auditing;
using Scorpio.DependencyInjection;

[Audited]
public class OrderAppService : IOrderAppService, ITransientDependency
{
    public virtual async Task SubmitAsync(string orderId)
    {
        await Task.Delay(10);
    }
}
```

创建作用域、调用服务，并在边界显式保存：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Scorpio;
using Scorpio.Auditing;

var bootstrapper = Bootstrapper.Create<AppModule>(options => options.UseAspectCore());
bootstrapper.Initialize();
using (bootstrapper)
{
    using var services = bootstrapper.ServiceProvider.CreateScope();
    var orders = services.ServiceProvider.GetRequiredService<IOrderAppService>();
    var auditing = services.ServiceProvider.GetRequiredService<IAuditingManager>();

    using (var audit = auditing.BeginScope())
    {
        await orders.SubmitAsync("A-1001");
        AuditSaveResult result = await audit.SaveAsync();
    }
}
```

`MyAuditStore` 是示例占位名，需由应用实现 `IAuditingStore.SaveAsync(AuditInfo, CancellationToken)`。`BeginScope()` 与 `Dispose()` 不会自动保存；`SaveAsync()` 才冻结并保存，默认没有可重试队列或持久化。

## 快速开始：ASP.NET Core

```csharp
using Microsoft.Extensions.DependencyInjection;
using Scorpio.Auditing;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IAuditingStore, MyAuditStore>();
builder.Services.AddScorpioAuditing(options =>
{
    options.ApplicationName = "Orders.Api";
    options.IsEnabledForAnonymousUsers = false; // 默认值
});
builder.Services.AddControllers();
builder.Services.AddAuditingMvc();
// 使用 Razor Pages 时再加：builder.Services.AddAuditingRazorPages();

var app = builder.Build();

app.UseAuthentication();
app.UseScorpioAuditing(); // 在认证之后，获得 HttpContext.User
app.UseAuthorization();
app.MapControllers();
app.Run();
```

- 中间件只对已认证请求建立并保存作用域；匿名请求不记录，除非 `IsEnabledForAnonymousUsers = true`。
- MVC / Razor Pages 过滤器只为带 `[Audited]` 的入口动作自动记录，不自动记录 Minimal API 端点；端点内可手动 `scope.AddAction(...)`。
- 响应收尾时保存，最长等待 `AuditSaveTimeout`（默认 5 秒），不使用 `RequestAborted`；超时或存储失败只记日志，不改变响应或原始业务异常。
- ASP.NET Core 注册不会自动让 `[Audited]` 的服务方法经过代理。需要服务级审计时，另外按宿主方式接入 Scorpio 模块和代理适配。

详见 [ASP.NET Core 集成](docs/aspnetcore.md)。

## 行为要点

- 只有在作用域存在且 `IsEnabled` 为 `true` 时才记录；无标记的调用直接透传。
- 标记判定采用最具体声明优先：实现方法 → 映射的接口方法 → 实现类型 → 接口；同一级 `[DisableAuditing]` 优先于 `[Audited]`。
- 动作记录类型全名、方法名、开始时间（UTC）与仅包裹业务执行的耗时；启用参数采集时记录脱敏后的 JSON 字符串。
- 同步与异步调用均由代理适配包装为 `Task`；业务异常原样重抛，同时记录动作和异常快照。
- 嵌套 `BeginScope()` 各自独立，内层动作不计入外层；保存开始后忽略新的动作和异常；同一作用域重复 `SaveAsync()` 共享一次保存结果。
- 无动作的作用域返回 `Skipped` 且不调用存储；贡献者或存储失败被吸收并记录日志，分别继续或返回 `Failed`；保存令牌已取消返回 `Canceled`。

## 主要选项

| 选项 | 默认值 | 说明 |
| --- | --- | --- |
| `IsEnabled` | `true` | 关闭后不记录动作，Web 中间件也不建立作用域 |
| `ApplicationName` | 入口程序集名 | 审计记录中的应用名字；空值时回退 |
| `IsEnabledForAnonymousUsers` | `false` | Web 边界是否为未认证请求审计；核心拦截器本身不判断登录 |
| `AuditSaveTimeout` | 5 秒 | Web 边界保存的最长等待；`<= 0` 不启动超时计时 |
| `CaptureParameters` | `false` | 是否采集参数；开启前务必读隐私说明 |
| `IncludeStackTrace` | `false` | 异常快照是否包含堆栈 |
| `MaxParameterLength` | `4096` | 参数 JSON 最大字符数；超长整段替换为 `"[TRUNCATED]"`；负值不限制 |
| `MaxExceptionMessageLength` | `2048` | 异常消息最大字符数，超出截断并标注 |
| `MaxStackTraceLength` | `8192` | 堆栈最大字符数，超出截断并标注 |
| `MaxActionsPerScope` | `200` | 每作用域最多保留的动作数；超出丢弃新动作并累计 `DroppedActions`；`<= 0` 时丢弃全部 |
| `IgnoredParameterNames` | 敏感名集合 | 顶层参数名包含任一项（忽略大小写）时值替换为 `"[REDACTED]"` |
| `IgnoredTypes` | 流/表达式/委托/任务/令牌等 | 命中类型以 `"[IGNORED]"` 代替，不读取成员 |

默认敏感名包括 `password`、`passwd`、`pwd`、`secret`、`token`、`accessToken`、`refreshToken`、`authorization`、`cookie`、`connectionString`、`apiKey`、`privateKey`、`credential`、`credentials`。

## 隐私与生产使用

> 审计记录天然含有敏感数据。默认策略是**少采集**：不采参数、不采堆栈、匿名请求不建记录。默认的 `SimpleLogAuditingStore` 会把整条记录写入日志，只适合开发或低敏场景，不保证持久化；生产必须注册自己的可靠存储并评估日志、访问权限与保留期限。

脱敏只覆盖顶层参数名；嵌套对象属性即使名叫 `password` 也不会被名称规则替换，只会在顶层命中时整个参数被替换。对象公共 getter 可能在序列化时被执行。开启参数采集前请阅读 [隐私、脱敏与资源边界](docs/privacy-and-limits.md)。

## 构建、测试与打包

需要 .NET SDK 10.0 或更高（`build.config` 中的 10.0.100 是最低版本；系统 SDK 已满足时沿用，缺失或过旧时安装到仓库本地 `.dotnet/`）；`net10.0` 是可执行的现代目标，`netstandard2.0` 是兼容资产。在完整工作区中默认引用同级 Core 源码；独立 checkout / 包模式使用版本化的 NuGet 依赖。

```powershell
./build.ps1 --openCoverage=false                 # Clean → Build → Test → 覆盖率报告
./build.ps1 --target=Build --configuration=Release
./build.sh --openCoverage=false                  # Bash 环境
```

默认目标还会生成可打开的 HTML 覆盖率报告（`.coverreports/index.html`）；自动化运行请加 `--openCoverage=false`。Cake 目标有 `Clean`、`Build`、`Test`、`Sonar`、`Package`、`Publish`、`Default`；本地不会执行 Sonar、打包或发布。CI 由 [GitHub Actions](.github/workflows/ci.yml) 运行：`dev` 分支非 PR 推送和 `v*` tag 触发构建并按条件发布，PR 与 `main` 推送只构建、测试和生成报告。`dev` 构建生成 `-dev.<run_number>` 每日包，tag 构建使用已提交版本后缀；PR 不发布。配置 `SONAR_TOKEN` 后启用 SonarCloud，推送需要 `NUGET_API_KEY`（源可选 `NUGET_SOURCE` / `NUGET_SYMBOL_SOURCE`，并兼容旧变量名）。独立版本字段在 `versions.props`。

当前预览未上传至 nuget.org。`Scorpio` / `Scorpio.Utilities` 0.1.5 是从同级 Core 源码本地打包的依赖包（nuget.org 当前公开最新为 0.1.2）；从本地打包产物验证安装时，需把 `artifacts/` 与包含这两个 0.1.5 包的同级 Core 本地 feed 一并作为 NuGet 源。详细流程、版本规则和发布前置条件见 [构建、版本与发布](docs/build-and-release.md)，实测日志摘要见 [验证记录](docs/verification.md)。

## 文档

- [核心快速开始与作用域语义](docs/getting-started.md)
- [ASP.NET Core 集成](docs/aspnetcore.md)
- [隐私、脱敏与资源边界](docs/privacy-and-limits.md)
- [从旧版迁移（breaking changes 对照）](docs/migration-from-legacy.md)
- [生产部署、存储与故障顺序](docs/deployment.md)
- [构建、版本与发布](docs/build-and-release.md)
- [验证记录](docs/verification.md)

## 许可证

[MIT](LICENSE)
