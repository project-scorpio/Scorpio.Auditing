using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 将整条审计记录写入 <see cref="ILogger"/> 的默认存储，只适用于开发或低敏感度场景，不保证持久化。
    /// </summary>
    public sealed class SimpleLogAuditingStore : IAuditingStore
    {
        private readonly ILogger<SimpleLogAuditingStore> _logger;

        /// <summary>
        /// 创建日志存储；日志器可为 <c>null</c>，此时静默丢弃。
        /// </summary>
        /// <param name="logger">日志记录器。</param>
        public SimpleLogAuditingStore(ILogger<SimpleLogAuditingStore> logger)
        {
            _logger = logger;
        }

        /// <inheritdoc />
        public Task SaveAsync(AuditInfo info, CancellationToken cancellationToken = default)
        {
            try
            {
                if (info == null)
                {
                    throw new ArgumentNullException(nameof(info));
                }

                _logger?.LogInformation(
                    "Audit {AuditId} for application {ApplicationName}: {AuditInfo}",
                    info.Id,
                    info.ApplicationName,
                    info);
            }
            catch
            {
                // The log store is best-effort; logging failures must never escape into business code.
            }

            return Task.CompletedTask;
        }
    }
}
