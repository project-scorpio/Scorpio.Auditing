# 隐私、脱敏与资源边界

审计轨迹天然包含用户、动作、业务参数与异常。本包按**默认少采集、显式扩展、审计失败不破坏业务**设计。默认日志存储会把整条审计记录写进日志系统，只适合开发或低敏场景；生产请接入自己的持久化存储并做隐私评审。

## 默认值

- `CaptureParameters = false`：不采集参数，`AuditActionInfo.Parameters` 为 `null`；动作仍记录。
- `IncludeStackTrace = false`：异常快照不保存堆栈；异常 `Message` 仍会保存，消息本身可能含敏感内容。
- `IsEnabledForAnonymousUsers = false`：Web 中间件默认不为匿名请求创建作用域。
- `MaxParameterLength = 4096`、`MaxExceptionMessageLength = 2048`、`MaxStackTraceLength = 8192`、`MaxActionsPerScope = 200`。
- `SimpleLogAuditingStore` 不是可靠持久化；默认存储不保证送达，也可能把敏感信息写入应用日志。

## 启用参数采集时的实际规则

以下规则描述当前实现，不构成“数据脱敏合规保证”：

1. **只对顶层参数名做名称脱敏。** `AuditingOptions.IgnoredParameterNames` 默认包含 `password`、`passwd`、`pwd`、`secret`、`token`、`accessToken`、`refreshToken`、`authorization`、`cookie`、`connectionString`、`apiKey`、`privateKey`、`credential`、`credentials`。若顶层参数名**包含**任一项（`IndexOf`，`OrdinalIgnoreCase`），整个参数替换为 `"[REDACTED]"`，包括其嵌套内容。
2. **嵌套属性不会按名称脱敏。** 例如 `LoginRequest { UserName, Password }` 作为顶层参数 `request` 时，名称 `request` 不命中敏感集合，因此其 `Password` 属性仍可能被记录。需要在调用前裁剪 DTO、将敏感值移出被审计方法签名，或自定义更安全的记录入口；不要把默认名称列表当作字段级 DLP。
3. **对象公共 getter 会被执行。** 参数序列化会读取公共可读实例属性。带业务副作用的 getter 可能改变状态或抛错；默认关闭采集，建议只对简单 DTO / 值类型参数开启，不建议对实体、流、服务或任意复杂对象开启。getter 抛错时该属性降级为 `"[UNSERIALIZABLE]"`。
4. **`IgnoredTypes` 命中即整体忽略。** 默认包括 `Stream`、`Expression`、`Delegate`、`Task`、`ValueTask`、开放泛型 `ValueTask<>`、`CancellationToken`、`IServiceProvider`（以及这些类型的可赋值实例/开放泛型基类）。命中时返回 `"[IGNORED]"`，不读取成员。它们是类型黑名单，不是自动敏感字段分类器。
5. **集合、字典与循环引用。** 非简单类型按公共属性展开；字典的键字符串化后逐值清理，`IEnumerable` 逐项清理。循环引用、达到深度上限（32）或不可序列化时使用 `"[UNSERIALIZABLE]"`；只有简单 BCL 值类型（含 `byte[]`）按原值处理，其他复杂类型的对象形态由清理器决定，不保证与旧 Newtonsoft 输出相同。
6. **超长参数整段丢弃。** 序列化 JSON 字符数超过 `MaxParameterLength`（默认 4096，负值表示不限制）时，整个 `Parameters` 字段替换为合法 JSON 字符串 `"[TRUNCATED]"`，不会截断成半截 JSON；动作本身仍保留。单个参数/键的准备错误降级为占位符，整体序列化失败为 `"[UNSERIALIZABLE]"`。
7. **异常也含敏感信息。** 记录 `TypeName`、`Message`（有长度上限，超出附加截断标记）和可选 `StackTrace`；不会保存原始 `Exception` 对象引用或 `InnerException` 图。异常消息可能包含连接字符串、SQL 片段或业务数据；启用 `IncludeStackTrace=true` 还会带入代码路径与局部符号，应先做隐私评估。

## 扩展字段、存储与日志

- `AuditInfo.ExtraProperties` 与 `AuditActionInfo.ExtraProperties` 是可信贡献者/业务写入的字典，**不做递归脱敏、不受参数长度上限约束**。写入方必须自行脱敏并控制大小；建议加应用前缀键（如 `"Orders.ClientIp"`）避免冲突。
- `AuditInfo` 包含 `UserId`/`UserName`、模拟操作者字段（由应用填写）、时间与耗时；审计本身是一种用户行为跟踪，应受访问控制、保留期限、擦除/导出政策约束。
- `SimpleLogAuditingStore` 使用 `ILogger.LogInformation("Audit {AuditId} ...: {AuditInfo}", ...)` 记录整条对象和异常详情；日志提供方的格式化、采样、丢弃、保留策略决定最终暴露范围。默认实现捕获日志异常后静默，不保证落盘。
- 应用实现 `IAuditingStore` 时应把审计数据与业务数据同级别保护，避免在 `ExtraProperties` 中写入未脱敏的令牌、密钥、完整 HTTP 头或请求体。中间件不读取请求体，但它会记录业务自己写入的参数与异常。

## 资源与失败边界

- 每作用域最多保留 `MaxActionsPerScope` 个动作（默认 200）；超出时丢弃新动作并在 `DroppedActions` 自增；`<= 0` 时丢弃全部。动作参数、异常消息、堆栈与对象清理深度有上限，防止异常循环或大对象让内存无界。
- 参数准备或审计加入动作/异常的任何错误被记录并隔离，不阻断业务调用；业务异常始终按原类型与堆栈重抛。存储/贡献者异常同样不抛给业务，但保存在正常路径上仍需完成；审计不是业务事务的一部分，不参与回滚。
- 保存结果 `Failed`/`Canceled` 不会由 `SaveAsync` 抛出；调用方与监控应观察结果与日志。默认日志可能因日志级别、采样、提供方故障或进程退出而丢失记录。
- 无后台线程、不做同步 I/O；async 路径使用 `ConfigureAwait(false)`，不会依赖请求同步上下文。保存由显式 `SaveAsync` 或 Web 边界触发；业务停止后不会再补录。并发 `AddAction` 由锁保护，动作顺序按获取锁顺序，不保证跨线程调用顺序一致。
- Web 端保存最长等待默认 5 秒（`AuditSaveTimeout`），超时/宿主停止只取消保存并记日志，不阻止响应完成之外的事务回滚；配置长超时会增加排空压力，非正数不启动计时。
- 不包含持久化数据库、重试/发件箱、去重幂等或跨进程汇总；这些属于应用存储或多出的扩展设计。不要把默认日志当合规审计存档。
