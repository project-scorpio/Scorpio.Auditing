# ASP.NET Core 集成

`Scorpio.Auditing.AspNetCore` 面向 `net10.0`，使用 `Microsoft.AspNetCore.App`，依赖 `Scorpio.Auditing` 核心包。它提供请求级作用域、未处理异常捕获、MVC / Razor Pages 入口动作记录与 `HttpContext.User` 读取；不包含代理实现。

## 注册与中间件顺序

```csharp
using Microsoft.Extensions.DependencyInjection;
using Scorpio.Auditing;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IAuditingStore, MyAuditStore>();
builder.Services.AddScorpioAuditing(options =>
{
    options.ApplicationName = "Orders.Api";
    options.AuditSaveTimeout = TimeSpan.FromSeconds(5);
    options.IsEnabledForAnonymousUsers = false;
});
builder.Services.AddControllers();
builder.Services.AddAuditingMvc();
// 使用 Razor Pages 时：builder.Services.AddAuditingRazorPages();

var app = builder.Build();

app.UseAuthentication();
app.UseScorpioAuditing();
app.UseAuthorization();
app.MapControllers();
app.Run();
```

- `AddScorpioAuditing(Action<AuditingOptions> configure = null)` 可重复调用；注册核心服务、日志、Options、`IHttpContextAccessor`、默认存储与 ASP.NET Core 过滤器；它用 `TryAdd` 保留已有 `IAuditSerializer`、`IAuditingStore` 等实现，并总是把 `ICurrentPrincipalAccessor` 替换为从 `HttpContext.User` 读取的 scoped 实现。应用可先注册自己的 `IAuditingStore` 单例/作用域实现来替代默认日志存储。
- `AddAuditingMvc()` 向 MVC 全局过滤器注册 `AuditingActionFilter`（order -2000），只为带 `[Audited]` 的控制器动作记录；标识应写在 action 方法或 controller 类型上，规则同核心。`AddAuditingRazorPages()` 对应 Razor Page 处理程序。不要重复注册全局过滤器。
- `UseScorpioAuditing()` 应放在 `UseAuthentication()` 之后，使 `HttpContext.User` 已确定；放在 `UseAuthorization()` 之前，并位于希望记录其未处理异常的下游中间件之外（更靠前）。如果异常被更靠前的处理器先吞掉，审计中间件看不到它。
- 应用应提供自己的 `IAuditingStore` 用于生产；默认 `SimpleLogAuditingStore` 只适合开发或低敏场景。

## 作用域与保存

每个满足 `IsEnabled == true` 且（请求用户已认证或 `IsEnabledForAnonymousUsers == true`）的 HTTP 请求，中间件创建独立作用域：

1. 调用后续管道。
2. 如果后续管道抛出未处理异常，调用 `scope.AddException(ex)` 后原样重抛（不修改响应状态、异常类型或处理）。
3. `finally` 中始终尝试 `scope.SaveAsync(...)`，无动作时核心返回 `Skipped` 且不调用存储；最后 Dispose 作用域。
4. 保存使用独立超时（`AuditSaveTimeout`，默认 5 秒，`<= 0` 不启动超时计时）并与 `IHostApplicationLifetime.ApplicationStopping` 链接，**不使用 `RequestAborted`**：客户端断开不会直接取消审计保存。超时、保存失败与存储异常只记日志，不改变响应或原始业务异常；不会自动重试。

保存发生在请求结束、响应完成前的管道中，慢存储会占用请求时间（最长受超时约束）。预览版没有后台队列；高吞吐应用应让 `IAuditingStore` 做有界、可靠的异步缓冲或另行评估后续扩展。

## 用户与匿名

- 默认 `IsEnabledForAnonymousUsers = false`：匿名请求不建立作用域、不记动作，即使控制器标了 `[Audited]`。
- 设为 `true` 后匿名请求也建立作用域，`AuditInfo.UserId`/`UserName` 为空，`AuditActionInfo` 正常记录。
- 中间件只读 `HttpContext.User`，不读取请求体；`AuditInfo.UserId` 优先取 `ClaimTypes.NameIdentifier`，兼容 `"sub"`；`UserName` 取 `Identity.Name`，为空时尝试 `Name`、`"name"`、`"preferred_username"` claim。认证后异步 `await` 仍从 scoped `HttpContextCurrentPrincipalAccessor` 读取当前请求主体，不落回线程静态 principal。
- `ImpersonatorUserId`/`ImpersonatorUserName` 默认留空，适配包不猜测模拟登录约定；需要时由业务贡献者填充。

## 哪些入口会自动记录

- **MVC 控制器动作**：`AddAuditingMvc()` 生效且 action 或 controller 命中 `[Audited]` 规则时，`AuditingActionFilter` 记录该入口动作、参数摘要和耗时；参数遵循 `CaptureParameters` 与隐私规则。动作入口仍要存在由中间件建立的请求作用域。
- **Razor Pages**：显式调用 `AddAuditingRazorPages()` 后同理。
- **Minimal API / 其他端点**：首版**不会自动拦截**。需要时在端点内手动调用 `scope.AddAction(new AuditActionInfo { ... })`（可从 `HttpContext.RequestServices.GetRequiredService<IAuditingManager>().Current` 取当前作用域），或等待未来 endpoint filter 支持。
- 若控制器同时被代理，过滤器用 `CrossCuttingConcerns.Applying` 标记该入口，拦截器对同一目标入口跳过以避免重复记录；控制器内部再调用另一个被审计的代理服务仍会各记一条，这是期望的调用轨迹。
- 如果动作内部已被 MVC 异常过滤器处理（`ExceptionHandled` 且有 `Exception`），`AuditingActionFilter` 会把该异常作为快照加入审计；未处理异常由中间件记录并原样抛出。两者记录的是各自观察点，不应靠审计去控制异常处理流程。
- 只有过滤器/代理动作才产生 `Actions`；中间件自己只负责作用域与未处理异常。没有动作的请求即使有未处理异常，`SaveAsync` 仍返回 `Skipped`，**异常快照本身不能触发保存**。需要“无动作也要记录异常”的场景，请显式 `AddAction` 或作为业务贡献另行设计。

## 与服务方法审计一起使用

`AddScorpioAuditing` 不注册任何动态代理，不会让 `[Audited]` 的服务方法自动被拦截。若同一主机还要自动审计服务方法，宿主需按 Scorpio Core 的模块方式接入代理适配（例如核心启动 `Bootstrapper` + `UseAspectCore()`），并正确注册 `AuditingModule`。不要把 `AddScorpioAuditing` 当作完整的代理宿主；两种机制可以共存，去重只避免同一入口重复。

## 取消与故障

- 客户端断开/请求取消不会直接取消保存；长超时配置应小于或等于请求排空预算，避免优雅停机被拖住；宿主停止时保存会被取消并记录。
- 存储慢或抛异常不会让 HTTP 响应变成 500，也不会覆盖原始业务异常；但内存中的审计记录可能在超时/停止时丢失，正式环境请配合可靠的 `IAuditingStore` 与日志告警。
- 保存后的结果（`Failed`/`Canceled`）为此请求的返回状态，不抛给调用方；建议在存储实现内埋点或用日志监控。
