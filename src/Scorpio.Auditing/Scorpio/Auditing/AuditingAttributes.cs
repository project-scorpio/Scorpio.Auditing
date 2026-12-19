using System;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 标记类型、接口或方法需要记录审计动作。仅在已有审计作用域内生效。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Interface, Inherited = true)]
    public sealed class AuditedAttribute : Attribute
    {
    }

    /// <summary>
    /// 标记类型、接口或方法不记录审计动作；同一级别同时出现 <see cref="AuditedAttribute"/> 时本属性优先。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Interface, Inherited = true)]
    public sealed class DisableAuditingAttribute : Attribute
    {
    }

    /// <summary>
    /// 标记接口：实现该接口的类型默认启用审计，与类型上的 <see cref="AuditedAttribute"/> 含义相同。
    /// </summary>
    public interface IAuditingEnabled
    {
    }
}
