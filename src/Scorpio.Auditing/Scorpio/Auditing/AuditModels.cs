using System;
using System.Collections.Generic;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 一条审计记录，描述一次作用域内收集到的动作、异常和业务扩充信息。
    /// </summary>
    public class AuditInfo
    {
        /// <summary>
        /// 审计记录的唯一标识。
        /// </summary>
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>
        /// 应用名称，来自 <see cref="AuditingOptions.ApplicationName"/>，为空时回退到入口程序集名。
        /// </summary>
        public string ApplicationName { get; set; }

        /// <summary>
        /// 当前用户标识。
        /// </summary>
        public string UserId { get; set; }

        /// <summary>
        /// 当前用户名。
        /// </summary>
        public string UserName { get; set; }

        /// <summary>
        /// 模拟操作者的用户标识，由宿主或贡献者按自身约定填写。
        /// </summary>
        public string ImpersonatorUserId { get; set; }

        /// <summary>
        /// 模拟操作者的用户名，由宿主或贡献者按自身约定填写。
        /// </summary>
        public string ImpersonatorUserName { get; set; }

        /// <summary>
        /// 作用域创建时间（UTC）。
        /// </summary>
        public DateTimeOffset StartedAt { get; set; }

        /// <summary>
        /// 从创建作用域到保存冻结时刻的耗时，包含业务执行时间。
        /// </summary>
        public TimeSpan ExecutionDuration { get; set; }

        /// <summary>
        /// 已记录的动作。保存后按只读数据使用，调用方不应再修改。
        /// </summary>
        public IList<AuditActionInfo> Actions { get; } = new List<AuditActionInfo>();

        /// <summary>
        /// 已记录的异常信息。
        /// </summary>
        public IList<AuditExceptionInfo> Exceptions { get; } = new List<AuditExceptionInfo>();

        /// <summary>
        /// 供贡献者或业务扩充的字段；内容由写入方负责脱敏和大小控制。
        /// </summary>
        public IDictionary<string, object> ExtraProperties { get; } = new Dictionary<string, object>();

        /// <summary>
        /// 超过 <see cref="AuditingOptions.MaxActionsPerScope"/> 后被丢弃的动作数量。
        /// </summary>
        public int DroppedActions { get; set; }
    }

    /// <summary>
    /// 一次被审计方法调用的动作信息。
    /// </summary>
    public class AuditActionInfo
    {
        /// <summary>
        /// 被调用实现类型的全名；通过接口调用时仍记录实现类型。
        /// </summary>
        public string TypeName { get; set; }

        /// <summary>
        /// 被调用方法的名称。
        /// </summary>
        public string MethodName { get; set; }

        /// <summary>
        /// 脱敏后的参数 JSON 字符串；未启用参数采集时为 <c>null</c>，失败或超长时为占位 JSON 字符串。
        /// </summary>
        public string Parameters { get; set; }

        /// <summary>
        /// 方法调用开始时的时间（UTC）。
        /// </summary>
        public DateTimeOffset StartedAt { get; set; }

        /// <summary>
        /// 仅包裹业务调用本身的耗时，不含参数准备和审计记录开销。
        /// </summary>
        public TimeSpan ExecutionDuration { get; set; }

        /// <summary>
        /// 动作的扩充字段。
        /// </summary>
        public IDictionary<string, object> ExtraProperties { get; } = new Dictionary<string, object>();
    }

    /// <summary>
    /// 不包含原始 <see cref="Exception"/> 对象引用的审计异常快照。
    /// </summary>
    public class AuditExceptionInfo
    {
        /// <summary>
        /// 异常类型全名。
        /// </summary>
        public string TypeName { get; set; }

        /// <summary>
        /// 经过长度限制的异常消息；消息可能包含敏感信息。
        /// </summary>
        public string Message { get; set; }

        /// <summary>
        /// 仅在启用 <see cref="AuditingOptions.IncludeStackTrace"/> 时记录的堆栈，可能经过截断。
        /// </summary>
        public string StackTrace { get; set; }
    }

    /// <summary>
    /// <see cref="IAuditScope.SaveAsync"/> 的结果。
    /// </summary>
    public enum AuditSaveResult
    {
        /// <summary>
        /// 作用域没有动作，未调用存储。
        /// </summary>
        Skipped,

        /// <summary>
        /// 存储已成功完成。
        /// </summary>
        Saved,

        /// <summary>
        /// 存储失败；异常已记录，不向调用方抛出。
        /// </summary>
        Failed,

        /// <summary>
        /// 调用方令牌在保存期间取消；未调用存储或存储已协作取消。
        /// </summary>
        Canceled,
    }

    /// <summary>
    /// 传递给 <see cref="IAuditContributor"/> 的上下文。
    /// </summary>
    public sealed class AuditContributionContext
    {
        /// <summary>
        /// 创建贡献上下文。
        /// </summary>
        /// <param name="serviceProvider">保存动作所在作用域的服务提供者，可用于解析依赖。</param>
        /// <param name="auditInfo">即将保存的审计记录。</param>
        public AuditContributionContext(IServiceProvider serviceProvider, AuditInfo auditInfo)
        {
            ServiceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            AuditInfo = auditInfo ?? throw new ArgumentNullException(nameof(auditInfo));
        }

        /// <summary>
        /// 保存动作所在作用域的服务提供者。
        /// </summary>
        public IServiceProvider ServiceProvider { get; }

        /// <summary>
        /// 即将保存的审计记录。
        /// </summary>
        public AuditInfo AuditInfo { get; }
    }
}
