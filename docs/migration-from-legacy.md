# 从旧版 Scorpio.Auditing 迁移

本次是从旧 `scorpio` 仓库中 `Scorpio.Auditing` 到独立 `project-scorpio/Scorpio.Auditing` 的**有意破坏性重设计**，面向 Scorpio.Core 0.1.5 与新的 AOP 抽象。它保留核心概念与名字（`AuditingModule`、`AuditingOptions`、`[Audited]`、作用域、存储），但不是把旧 DLL 换一个版本号：没有旧二进制兼容，也没有旧源码直接替换层；不提供 `Scorpio.Auditing.Legacy` 兼容项目、Newtonsoft.Json 依赖或旧日志/数据库格式承诺。

如果你仍在旧 `scorpio` 仓库的工程上，请继续使用旧实现，或先把业务迁移到 Scorpio.Core 模块/DI/代理体系，再接入本包。旧 `scorpio` 已标记 legacy 并归档，不再接收新功能。

## API 对照

| 旧实现 | 新实现 | 迁移说明 |
| --- | --- | --- |
| `AuditingModule`、`AuditingOptions` | 同名保留 | 选项有增删和默认值收紧；见下表 |
| `AuditedAttribute`、`DisableAuditingAttribute`、`IAuditingEnabled` | 同名保留 | 判定改为最具体声明优先，覆盖继承、接口映射与同一级 Disable 优先 |
| `IAuditingManager.Current` / `BeginScope()` | 同名，`BeginScope()` 返回 `IAuditScope` | 作用域不自动保存；内层作用域独立记录，动作不进外层 |
| `IAuditSaveHandle.Save()` / `SaveAsync()` | `IAuditScope.SaveAsync(CancellationToken)` | 移除同步 `Save` 与 AsyncHelper 包装；返回 `AuditSaveResult` 枚举，重复调用共享一次存储结果 |
| `AuditInfo` | 同名新模型 | `ExecutionTime` → `StartedAt`（UTC）；新增 `Id`、`Exceptions`、`DroppedActions`；注释辅助改为 `ExtraProperties` |
| `AuditActionInfo` | 同名新模型 | `ServiceName` → `TypeName`；`Parameters` 是脱敏 JSON 字符串或 `null`；新增动作级 `ExtraProperties` |
| `AuditInfoWapper`（旧拼写） | 删除 | 使用 `AuditContributionContext.AuditInfo`；不提供兼容别名 |
| `IAuditContributor.PreContribute/PostContribute` | `ContributeAsync(AuditContributionContext, CancellationToken)` | 只在存储前调用一次；移除后置阶段。单个失败继续后续贡献者与存储 |
| `AuditingOptions.Contributors` | 从 DI 解析 `IEnumerable<IAuditContributor>` | 不再在 Options 中持有实例；按注册顺序调用 |
| `IAuditSerializer.Serialize(object)` | 同名 | 默认由 Newtonsoft.Json 改为 System.Text.Json；记录格式不同，不承诺读旧 JSON |
| `IAuditingStore.SaveAsync(AuditInfo)` | `SaveAsync(AuditInfo, CancellationToken = default)` | 需要配合取消令牌；错误被吸收并返回 `Failed`，不抛给业务 |
| `IAuditingHelper` | 公共契约移除 | 手动记录可用 `IAuditScope.AddAction(new AuditActionInfo { ... })`；如后续有真实第三方需求再做兼容设计 |
| `AuditingStoreExtensions.Save` | 删除 | 不提供 sync-over-async；统一异步保存 |
| `AuditingInterceptor`、`SimpleLogAuditingStore` | 同名保留，重写 | 默认日志存储仍是日志，只适合低敏/开发，不保证持久化 |
| ASP.NET `AuditingMiddleware` / `AuditingActionFilter` / `AuditingPageFilter` | 移至独立包 `Scorpio.Auditing.AspNetCore` 并重写 | 命名空间变为 `Scorpio.AspNetCore.Auditing`（中间件、过滤器）和注册扩展所在的 `Microsoft.Extensions.DependencyInjection` / `Microsoft.AspNetCore.Builder`；旧依赖 `Scorpio.AspNetCore` 改为本独立包 |
| `UseAuditing` 等旧注册扩展 | `AddScorpioAuditing` + `AddAuditingMvc` / `AddAuditingRazorPages` + `UseScorpioAuditing` | 需要重新注册与排中间件顺序；见 [ASP.NET Core 集成](aspnetcore.md) |
| Newtonsoft.Json | 无依赖 | System.Text.Json 固定序列化选项；存储端需确认新格式 |
| 旧 `IAuditPropertySetter` / `IAuditingHelper` 等外围 helper | 不公开 | 业务层用 Manager/Scope、贡献者、存储与 `ExtraProperties` |

## 默认行为变化（迁移重点）

| 行为 | 旧默认（0.1.2） | 新默认（0.1.5-preview.1） |
| --- | --- | --- |
| 是否采集参数 | 采集（且用 Newtonsoft.Json） | **`CaptureParameters=false`**；参数为 `null` |
| 是否记录堆栈 | 记录 | **`IncludeStackTrace=false`** |
| 是否审计匿名请求 | 是 | **`IsEnabledForAnonymousUsers=false`**（Web 中间件不建作用域） |
| 保存方式 | Scope/handle 可由旧扩展保存、同步 Save 可用 | 仅显式 `await IAuditScope.SaveAsync(...)`；Dispose 不自动保存，无同步包装 |
| 保存结果 | 无统一结果枚举或 void | `AuditSaveResult`：`Skipped`/`Saved`/`Failed`/`Canceled`；`Failed`/`Canceled` 不抛 |
| 无动作保存 | 行为由旧实现决定 | 返回 `Skipped` 且不调用贡献者/存储 |
| 嵌套作用域 | 外层共享/包装语义 | 内层是**独立**记录，保存/释放不影响外层动作集合 |
| 超限保护 | 无统一严格上限 | 每作用域最多 200 动作，参数/消息/堆栈长度上限，超出丢弃/占位/截断 |
| 贡献者时机 | Pre + Post 两个方法 | 保存前一次 `ContributeAsync`；没有后置阶段 |
| 重复保存 | 旧行为不保证 | 同一作用域只执行一次存储并共享任务结果；保存开始后忽略新动作/异常 |
| 序列化 | Newtonsoft.Json | System.Text.Json，camelCase、忽略 null、有界深度；不读旧 JSON 格式兼容 |

## 迁移步骤

1. **升级宿主到 Scorpio.Core 0.1.5**，移除旧的 `Scorpio.AspNetCore`/旧 Core 引用，独立引入 `Scorpio.Auditing.AspNetCore`（若需要 Web）。
2. **替换启动模块**：`[DependsOn(typeof(AuditingModule))]`；在 `ConfigureServices` 配置 `AuditingOptions`，把旧 Options 中的 `Contributors` 改为 `services.AddScoped<IAuditContributor, ...>()` 或 `AddSingleton`（按依赖生命周期），把旧 `AuditingOptions` 中不存在的属性迁移为自定义贡献者/存储逻辑。
3. **重写自定义存储**：实现新的 `SaveAsync(AuditInfo, CancellationToken)`；旧字段 `ServiceName`、`ExecutionTime` 等按上表改为 `TypeName`、`StartedAt` 等；不要直接序列化旧模型或依赖旧 JSON 形状。检查存储是否吞异常或返回非 Task；现在失败应抛出让 Scope 转成 `Failed`，或正常完成表示成功。
4. **重写贡献者**：从 `PreContribute/PostContribute` 改单个 `ContributeAsync`；把旧 `AuditInfoWapper` 用法改为 `context.AuditInfo`；后置汇总移至业务存储/外层流程。
5. **替换作用域调用**：每个需要手动记录的边界使用 `IAuditingManager.BeginScope()`，用 `try/finally` 确保释放；在保存前完成业务，按需要的取消令牌 `await SaveAsync()`；去掉对同步 `Save`/`SaveAsync().GetAwaiter().GetResult()` 的调用及旧 handle 类型。不要期望 Dispose 保存。
6. **配置代理**：新 Core 不再内置具体代理；按宿主选择 Scorpio.Aspect 适配（如 `UseAspectCore()`），确保该方法返回代理，并要求服务是可由 DI 解析的 `virtual` 公共实例方法。`AuditingModule` 本身不会为所有服务自动生成代理。
7. **替换 Web 接入**：按 [ASP.NET Core 集成](aspnetcore.md) 使用 `AddScorpioAuditing` + `AddAuditingMvc`/`AddAuditingRazorPages` + 中间件；重新评估匿名请求是否记录、过滤器顺序与异常处理位置。旧 MVC 全局过滤器依赖的 `Scorpio.AspNetCore` 不再适用。Minimal API 首版不自动记录。
8. **迁移隐私策略**：显式开启 `CaptureParameters` 时先读 [隐私、脱敏与资源边界](privacy-and-limits.md)，按嵌套字段 DTO 重新裁剪、做字段级保护；不要期待旧 Newtonsoft 脱敏器行为逐字一致。异常消息与堆栈默认减少但并非安全边界。
9. **更新监控/测试**：断言新的 `AuditSaveResult`、UTC 时间、新的字段名和 JSON 字符串；旧测试若依赖 `AuditInfo` 旧结构、同步保存或旧格式，需要按新契约重写。存储侧若读取旧表，请新建 schema 或应用侧映射，审计包本身不提供数据库 schema 转换。

## 保持兼容的部分

- 核心审计术语与属性名（`Audited`、`DisableAuditing`、`IAuditingEnabled`、`AuditingModule`、`AuditingOptions`）。
- `IAuditingManager.Current` 与作用域随 `AsyncLocal` 流动、嵌套/并发的总体模型；业务异常仍原样传播，审计失败不能吞业务异常。
- `SimpleLogAuditingStore` 作为开发期日志存储的地位，以及它对敏感信息的警告。
- MVC / Razor Pages 的动作入口自动记录概念（具体扩展名、过滤器和注册方式变化见上）。

（迁移完成不意味着旧业务数据自动兼容；持久化记录、报表、离线分析需单独评估。）
