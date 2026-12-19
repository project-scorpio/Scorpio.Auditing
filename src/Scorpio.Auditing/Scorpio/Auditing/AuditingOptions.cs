using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 审计行为选项。默认不采集参数、不记录堆栈，也不为匿名用户创建作用域。
    /// </summary>
    public class AuditingOptions
    {
        private static readonly string[] _defaultIgnoredParameterNames =
        {
            "password", "passwd", "pwd", "secret", "token", "accessToken", "refreshToken",
            "authorization", "cookie", "connectionString", "apiKey", "privateKey", "credential", "credentials",
        };

        /// <summary>
        /// 是否启用审计；关闭时不记录动作且 Web 边界不创建作用域。默认 <c>true</c>。
        /// </summary>
        public bool IsEnabled { get; set; } = true;

        /// <summary>
        /// 审计记录的应用名称；为空时使用入口程序集名。
        /// </summary>
        public string ApplicationName { get; set; }

        /// <summary>
        /// Web 边界是否为未认证请求创建作用域。默认 <c>false</c>。
        /// </summary>
        public bool IsEnabledForAnonymousUsers { get; set; } = false;

        /// <summary>
        /// ASP.NET Core 边界保存审计记录的最长等待时间，默认 5 秒。
        /// 超时或宿主停止只取消保存，不影响响应和业务异常。
        /// </summary>
        public TimeSpan AuditSaveTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// 是否采集方法参数。默认 <c>false</c>；启用前应评估 DTO getter 的副作用与隐私风险。
        /// </summary>
        public bool CaptureParameters { get; set; } = false;

        /// <summary>
        /// 异常快照是否包含堆栈。默认 <c>false</c>。
        /// </summary>
        public bool IncludeStackTrace { get; set; } = false;

        /// <summary>
        /// 参数 JSON 的最大字符数；超过后整段替换为占位符。默认 4096。
        /// </summary>
        public int MaxParameterLength { get; set; } = 4096;

        /// <summary>
        /// 异常消息的最大字符数，超过后截断并标明。默认 2048。
        /// </summary>
        public int MaxExceptionMessageLength { get; set; } = 2048;

        /// <summary>
        /// 异常堆栈的最大字符数，超过后截断并标明。默认 8192。
        /// </summary>
        public int MaxStackTraceLength { get; set; } = 8192;

        /// <summary>
        /// 单个作用域最多保留的动作数；超过后丢弃新动作并增加 <see cref="AuditInfo.DroppedActions"/>。默认 200。
        /// </summary>
        public int MaxActionsPerScope { get; set; } = 200;

        /// <summary>
        /// 参数名中包含任一配置文本（大小写不敏感）时该参数值替换为 <c>"[REDACTED]"</c>。
        /// </summary>
        public ISet<string> IgnoredParameterNames { get; } = new HashSet<string>(_defaultIgnoredParameterNames, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 参数序列化时需要忽略的类型实例；命中后以占位符代替，不读取其成员。
        /// </summary>
        public IList<Type> IgnoredTypes { get; } = new List<Type>
        {
            typeof(Stream),
            typeof(Expression),
            typeof(Delegate),
            typeof(Task),
            typeof(ValueTask),
            typeof(ValueTask<>),
            typeof(CancellationToken),
            typeof(IServiceProvider),
        };
    }
}
