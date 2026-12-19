# 核心快速开始与作用域语义

## 注册

核心包依赖 `Scorpio` 0.1.5（及其 `Scorpio.Utilities` 0.1.5）。两个 0.1.5 Core 包尚未在 nuget.org 公开发布；本地预览还原时需要把同级 Core 的本地包 feed 与本仓库 `artifacts/` 一起加入 NuGet 源。模块需要 `[DependsOn(typeof(AuditingModule))]`：

```csharp
[DependsOn(typeof(AuditingModule))]
public sealed class AppModule : ScorpioModule
{
    public override void ConfigureServices(ConfigureServicesContext context)
    {
        context.Services.AddOptions<AuditingOptions>().Configure(options =>
        {
            options.ApplicationName = "Orders";
        });
        context.Services.AddSingleton<IAuditingStore, MyAuditStore>();
    }
}
```

`AuditingModule` 通过 `TryAdd` 注册默认实现，不覆盖容器中已有的 `IAuditingStore`、`IAuditSerializer` 或 `IAuditingManager`。在 `[DependsOn(typeof(AuditingModule))]` 的模块 `ConfigureServices` 里注册自定义存储（依赖模块先执行，后注册的实现会被解析），并确认 `GetRequiredService<IAuditingStore>()` 返回应用自己的类型。默认是 `SimpleLogAuditingStore`（日志，仅开发/低敏）。`AuditingModule` 只注册收集能力，不创建作用域、不自动保存。

## 服务方法审计

```csharp
public interface IOrderAppService
{
    Task SubmitAsync(string orderId);
}

[Audited]
public class OrderAppService : IOrderAppService, ITransientDependency
{
    public virtual async Task SubmitAsync(string orderId)
    {
        await Task.Delay(10);
    }
}
```

前提：值不能被绕过代理，方法必须是可拦截的 `virtual` 方法，服务通过 Scorpio 约定注册并由容器解析；代理由宿主选择的 Scorpio.Aspect 适配提供（例如 `Bootstrapper.Create<AppModule>(options => options.UseAspectCore())`）。直接 `new OrderAppService()`、非虚方法、静态方法、未接入代理的宿主都不会产生自动动作；可以手动调用 `IAuditScope.AddAction(...)` 补充记录。

拦截器按以下优先级判断是否审计，同一级 `[DisableAuditing]` 优先于 `[Audited]`：

1. 实现方法上的显式标记；再看实现方法映射到的接口方法上的显式标记。
2. 方法没有显式标记时看实现类型：`[DisableAuditing]` 关闭；`[Audited]` 或实现 `IAuditingEnabled` 开启。
3. 实现类型没有声明时看被调用接口：`[DisableAuditing]` 关闭；`[Audited]` 或继承 `IAuditingEnabled` 开启。
4. 都没有则不记录。

约定注册器只代理可能命中的类型。属性按继承与接口映射解析，不仅检查当前 `MethodInfo` 一层。

## 作用域生命周期

```csharp
var auditing = provider.GetRequiredService<IAuditingManager>();
using (var audit = auditing.BeginScope())
{
    await orders.SubmitAsync("A-1001");
    // audit.Info 此时可读，但保存前数据尚未冻结
    AuditSaveResult result = await audit.SaveAsync();
    // Skipped / Saved / Failed / Canceled
}
```

- `BeginScope()` 总是创建独立的新 `AuditInfo`，即使已有外层作用域；内层动作和异常不会进入外层。Dispose 恢复外层环境上下文。
- 应严格 LIFO（using 嵌套）释放；即使逆序释放也有防御性清理，但逆序释放属于调用错误，不自动保存。
- `Dispose()` 只退出环境上下文，不保存；`SaveAsync()` 不自动结束作用域，保存后应 Dispose。
- 首次 `SaveAsync()` 冻结记录（写入 `ExecutionDuration` 与最终状态）并开始一次保存；释放后仍可调用保存已收集的数据；同一作用域的后续 `SaveAsync()` 返回同一个任务结果，存储只执行一次。
- 保存开始后 `AddAction()`、`AddException()` 被忽略并记录警告。
- 当前作用域基于 `AsyncLocal` 随 ExecutionContext 流动。`await` 链和未抑制流的 `Task.Run` 可以访问它；后台任务若在作用域释放并保存后才执行，动作不会被记录；`ExecutionContext.SuppressFlow()` 或显式脱离上下文的任务不保证可收集。后台任务需要独立记录时请在自己的边界创建并保存新作用域。
- `IAuditingManager`、存储和贡献者通常为 scoped；不要把它注入 singleton 长期持有。被代理的 singleton 服务仍可通过环境上下文找到当前作用域，但不要在 singleton 注入 scoped 依赖。

## 保存与失败语义

| 场景 | 业务调用 | 审计行为 |
| --- | --- | --- |
| 无作用域 / `IsEnabled=false` / 未命中标记 | 正常执行 | 不记录 |
| 默认关闭参数采集 | 正常执行 | 动作照记，`Parameters=null` |
| 参数准备失败、循环引用或超深 | 正常执行 | 动作保留；对应参数或整段使用占位符，不抛 |
| 参数 JSON 超长 | 正常执行 | 整段为 `"[TRUNCATED]"`，不截成半截 JSON |
| 业务抛异常 | 原样重抛，类型与调用栈不变 | 动作和异常快照都记录；由边界保存 |
| 无动作时保存 | 无 | 返回 `Skipped`，贡献者和存储都不调用 |
| 贡献者失败/取消 | 不受影响 | 记日志，继续后续贡献者与存储；最终仍可能 `Saved` |
| 存储失败 | 不受影响 | 记错误日志，返回 `Failed` |
| 调用方保存令牌在贡献者/存储前已取消 | 不受影响（业务已执行） | 返回 `Canceled`，未调用存储时不会保存 |
| 存储在保存期间协作取消 | 不受影响 | 返回 `Canceled`；已写入的部分不保证回滚 |
| 超时（Web） | 响应和业务异常不受影响 | 取消保存并记日志；后续不自动重试 |

`SaveAsync` 不向调用方抛出存储或贡献者异常。日志只记录结构化参数与异常，不主动回显完整敏感参数；应用自己的存储仍需负责持久化失败的处理。`AuditSaveResult.Failed` 和 `Canceled` 需要调用方/监控观察，业务代码不必为此改分支。

## 存储与贡献者

```csharp
public interface IAuditingStore
{
    Task SaveAsync(AuditInfo info, CancellationToken cancellationToken = default);
}
```

- 应用替换默认存储，负责重试、持久化、脱敏后存档与保留策略；本包不提供数据库 schema、重试队列或事务回滚。
- `IAuditContributor.ContributeAsync(AuditContributionContext, CancellationToken)` 在存储前按 DI 注册顺序调用一次；用 `context.ServiceProvider` 解析依赖，向 `context.AuditInfo.ExtraProperties` 写扩充字段。单个贡献者失败不会阻止后续贡献者和存储。
- `ExtraProperties` 是贡献者/业务写入的 `IDictionary<string, object>`，不做递归脱敏或大小控制，写入方负责敏感信息与数据量；保存前需要能被存储/序列化处理。
- `IAuditSerializer.Serialize(object)` 默认 `JsonAuditSerializer` 使用 System.Text.Json（camelCase、忽略 null、限制深度）。替换序列化器会改变参数字符串格式，存储端不要假设旧 Newtonsoft 格式。
- 自定义 `IAuditingStore` 若使用默认日志，记录默认不是可靠持久化。生产部署建议见 [部署文档](deployment.md)。

## 记录字段

`AuditInfo`：`Id`、`ApplicationName`、`UserId`/`UserName`、`ImpersonatorUserId`/`ImpersonatorUserName`（默认空，由应用按模拟登录约定填）、`StartedAt`（UTC）、`ExecutionDuration`（从创建作用域到保存冻结，含业务执行；不是单个动作耗时）、`Actions`、`Exceptions`、`ExtraProperties`、`DroppedActions`。

- `UserId`：已认证 `ClaimsPrincipal` 的 `ClaimTypes.NameIdentifier` 或 `"sub"`；`UserName`：`Identity.Name`，为空时尝试 `ClaimTypes.Name`、`"name"`、`"preferred_username"`。非 `ClaimsPrincipal` 认证主体只填 `Identity.Name`。
- `AuditActionInfo`：`TypeName`（实现类型全名）、`MethodName`、`Parameters`（脱敏 JSON 或 `null`）、`StartedAt`（UTC）、`ExecutionDuration`（只包业务调用本身）、`ExtraProperties`。
- `AuditExceptionInfo`：`TypeName`、`Message`（有上限，可能含敏感信息）、`StackTrace`（仅 `IncludeStackTrace=true`，有上限）。不保存原始 `Exception` 对象引用。
- `AuditSaveResult`：`Skipped`（无动作未调用存储）、`Saved`、`Failed`、`Canceled`。
