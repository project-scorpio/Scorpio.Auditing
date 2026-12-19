# 生产部署、存储与故障顺序

本包是**审计采集与记录模型**，不是持久化产品。正式环境必须注册可靠 `IAuditingStore` 并接受审计数据治理；默认 `SimpleLogAuditingStore` 只写日志，可能被日志级别/采样/轮转丢弃，也可能记录完整敏感记录，仅用于开发或低敏场景。

## 上线检查清单

1. **存储实现**：应用注册 `IAuditingStore`（可 Scoped 或 Singleton，按实现依赖决定），确保其 `SaveAsync` 成功返回表示记录已可靠持久化/投递；持久化失败应抛出，让核心返回 `Failed` 并记错误日志。默认 `TryAddScoped<IAuditingStore, SimpleLogAuditingStore>` 不会覆盖已有实现；若在默认实现之后追加注册，应确认实际解析到的是自定义类型。
2. **有界与超时**：Web `AuditSaveTimeout` 默认 5 秒。配置应结合请求排空、Kestrel `ShutdownTimeout` 和存储延迟确定；不要把它设为无限大以掩盖慢存储。`<= 0` 会禁用超时计时，只保留宿主停止信号。
3. **不依赖重试队列**：本包没有后台队列、发件箱、重试、幂等或跨作用域汇总。要保证审计最终送达，需在 `IAuditingStore` 内部实现有界异步投递和重试，且明确“业务已成功、审计最终可能失败”的语义；不要把异步落库包装成成功带过错误。若业务要求强一致审计，需要另行设计与业务事务的耦合方案（本包不承诺）。
4. **监控**：捕获 `SaveAsync` 的返回：`Failed`、`Canceled`、`Skipped`；错误日志包含审计 `AuditId`。存储侧记录自己的延迟、失败、丢弃与队列深度。HTTP 聚合/告警不要依赖业务异常带出保存失败。
5. **隐私与保留**：按法律/合规要求设置访问控制、加密、保留期限与清理。开启 `CaptureParameters` 前确认顶层 DTO 中不含嵌套密码/令牌（名称规则只匹配顶层参数名）；开启 `IncludeStackTrace` 评估代码路径与业务数据泄露。贡献者写入的 `ExtraProperties` 自行脱敏和限长。
6. **代理范围**：核心方法审计依赖宿主接入的 Scorpio.Aspect 适配；升级代理/宿主前先跑回归 smoke（同步、异步、异常、参数脱敏）。ASP.NET Core 过滤器不需要代理，但 `[Audited]` 的服务调用仍需代理。
7. **版本与打包**：当前 `0.1.5-preview.1` 为预览，不应未经评估直接替代生产关键审计落库；正式发布需另行评审版本、NuGet 源与验收。

## 建议的 ASP.NET Core 管道顺序

```text
客户端
  │
  ▼
UseExceptionHandler / UseForwardedHeaders 等外层中间件
  ▼
UseRouting
  ▼
UseAuthentication              ← HttpContext.User 就绪
  ▼
UseScorpioAuditing             ← 创建 scope；捕获下游未处理异常；请求结束保存
  ▼
UseAuthorization
  ▼
UseEndpoints / MapControllers   ← AuditingActionFilter / PageFilter 记录 [Audited] 入口
  ▼
业务服务（若接入代理，AuditedInterceptor 记录动作）
  ▼
响应收尾：中间件以独立超时 await SaveAsync → Dispose scope（不重试）
```

- 放在 `UseAuthentication()` 之后，使 `IsAuthenticated`/claims 可见；放在 `UseAuthorization()` 之前，使被授权拒绝对应状态不改变审计范围；放在异常处理中间件之内，才能看到未处理异常。若 `UseExceptionHandler` 包在审计中间件内，它能处理异常，审计中间件看到的是被其重新抛出的原始异常；最终日志与响应状态仍由外层处理器决定。
- 如果自定义异常处理器在更外层捕获异常，审计中间件可能看不到该异常；审计记录只反映它观察到的未处理异常。`AuditingActionFilter` 会在 `ExceptionHandled` 时记录动作内已处理异常快照。
- 无动作请求不调用存储；只有异常快照没有 `Actions` 时 `SaveAsync` 返回 `Skipped`，不会保存异常。需要记录此类事件请在业务动作中显式 `scope.AddAction(...)` 或用其他日志/告警通道。
- 服务生命周期：`IAuditingManager` 为 Scoped，不要捕获到 Singleton 构造器长期持有；被代理的 Singleton 服务可在调用时通过环境作用域寻找当前 scope，但其构造依赖必须是 Singleton，不能自动注入 Scoped 依赖。作用域基于 `AsyncLocal`；后台任务要在独立边界自己 `BeginScope`、调用并 `SaveAsync`，不要依赖已退出请求的上下文继续收集。

## 故障与丢失语义

| 事件 | 业务结果 | 审计可能的结果 | 应怎么做 |
| --- | --- | --- | --- |
| 存储抛错或超时 | 不受影响（异常仍按业务传播） | `Failed`/`Canceled`；记录可能丢失 | 存储内部重试/告警；接受审计不参与业务事务 |
| 宿主停止/部署滚动 | 按宿主行为排空 | 保存信号取消；内存记录可能丢失 | 把 `AuditSaveTimeout` 与 `ShutdownTimeout` 对齐，存储支持优雅 flush |
| 客户端断开 `RequestAborted` | 下游可能取消业务 | 审计保存**不**使用该令牌；仍在超时内尝试 | 不要以客户端取消解释审计缺失，查日志与超时 |
| 贡献者异常 | 不受影响 | 该贡献者字段缺失；后续贡献者与存储继续，结果通常为 `Saved` | 告警日志与贡献者自测；不要依赖其对业务回滚 |
| Web 只记录异常但无动作 | 原始异常照旧 | `Skipped`（无动作），异常未保存 | 显式记录动作或另设事件上报 |
| 进程崩溃/被杀 | 业务同样中断 | 尚未保存的内存作用域丢失 | 存储端持久性、队列与宿主优雅停机配合 |
| 默认日志 provider 过滤或日志器为空 | 不受影响 | 日志存储静默完成或记录被丢弃 | 不用于生产持久审计 |

## 版本与部署顺序建议（从旧版切换）

1. 先升级/发布带新 Core 0.1.5 的应用候选；旧审计表与旧记录先保留只读，不删除旧数据。
2. 部署新 `IAuditingStore` 实现或适配层（新 JSON 字段与 UTC 时间戳、新的 `Id`），必要时双写新表；用离线脚本/报表适配把旧字段映射到新模型，而不是让审计包读旧表。
3. 应用接入 `Scorpio.Auditing.AspNetCore` 注册与管道顺序，先保持匿名默认不记录、参数默认不采集，观察请求率、保存耗时、失败率与丢失；确认监控与日志采集配置不会把敏感对象扩散。
4. 灰度启用 `CaptureParameters` / `IncludeStackTrace` / `IsEnabledForAnonymousUsers`，按业务类别分类评估隐私；为异常与审计事件配置告警，而不是仅业务异常报警。
5. 确认新包 tag/版本通过 CI 与预览打包后，再提升到正式版本与生产。旧 `scorpio` 是归档 legacy，不再作为回退目标接收新功能；需要回退时应保留上一版应用二进制与旧存储，而不是期望新包读写旧格式。

本预览版本未发布到 nuget.org，也未执行生产规模吞吐/故障注入基准；部署前请在目标环境做自己的负载、失去存储与优雅停机演练。
