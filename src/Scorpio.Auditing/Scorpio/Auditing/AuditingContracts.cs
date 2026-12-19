using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 当前异步上下文中的审计作用域管理器。
    /// </summary>
    public interface IAuditingManager
    {
        /// <summary>
        /// 当前异步上下文中的作用域；没有时为 <c>null</c>。
        /// </summary>
        IAuditScope Current { get; }

        /// <summary>
        /// 创建一条新的独立审计记录并遮蔽外层作用域。调用方负责保存与释放。
        /// </summary>
        IAuditScope BeginScope();
    }

    /// <summary>
    /// 一次审计收集边界。释放只退出环境上下文，不保存；保存需要显式调用 <see cref="SaveAsync"/>。
    /// </summary>
    public interface IAuditScope : IDisposable
    {
        /// <summary>
        /// 本作用域收集的审计记录。
        /// </summary>
        AuditInfo Info { get; }

        /// <summary>
        /// 添加一个已完成的动作。保存开始后调用会被忽略并记录警告。
        /// </summary>
        /// <param name="action">动作信息。</param>
        void AddAction(AuditActionInfo action);

        /// <summary>
        /// 把异常转换为安全快照加入当前记录；不保存原始异常对象。
        /// </summary>
        /// <param name="exception">要记录的异常。</param>
        void AddException(Exception exception);

        /// <summary>
        /// 尝试保存记录。第一次调用冻结数据并开始保存；后续调用共享同一结果，存储只执行一次。
        /// </summary>
        /// <param name="cancellationToken">只影响保存流程的取消令牌，不影响业务调用。</param>
        /// <returns>保存结果；存储或贡献者的异常不会抛给调用方。</returns>
        Task<AuditSaveResult> SaveAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 审计记录的目的地。实现负责持久化或转发，异常会被作用域吸收并返回 <see cref="AuditSaveResult.Failed"/>。
    /// </summary>
    public interface IAuditingStore
    {
        /// <summary>
        /// 保存一条已冻结的审计记录。
        /// </summary>
        /// <param name="info">审计记录。</param>
        /// <param name="cancellationToken">保存取消令牌。</param>
        /// <returns>异步保存任务。</returns>
        Task SaveAsync(AuditInfo info, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 审计数据序列化器；默认实现使用 System.Text.Json。
    /// </summary>
    public interface IAuditSerializer
    {
        /// <summary>
        /// 将值序列化为字符串。
        /// </summary>
        /// <param name="value">要序列化的值。</param>
        /// <returns>序列化结果。</returns>
        string Serialize(object value);
    }

    /// <summary>
    /// 在存储前按注册顺序扩充审计记录的贡献者。贡献者不负责持久化。
    /// </summary>
    public interface IAuditContributor
    {
        /// <summary>
        /// 扩充即将保存的记录；单个贡献者失败不会阻止后续贡献者和存储。
        /// </summary>
        /// <param name="context">贡献上下文。</param>
        /// <param name="cancellationToken">保存取消令牌。</param>
        /// <returns>异步贡献任务。</returns>
        Task ContributeAsync(AuditContributionContext context, CancellationToken cancellationToken = default);
    }
}
