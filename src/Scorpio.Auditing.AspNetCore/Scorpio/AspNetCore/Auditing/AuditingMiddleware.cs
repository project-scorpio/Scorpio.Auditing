using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Scorpio.Auditing;

namespace Scorpio.AspNetCore.Auditing
{
    /// <summary>
    /// 为每个启用的 HTTP 请求创建独立审计作用域，在请求结束时显式保存未处理异常快照。
    /// 中间件不读取请求体，也不自动采集 MVC 动作；自动动作由过滤器或拦截器记录。
    /// </summary>
    public sealed class AuditingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<AuditingMiddleware> _logger;
        private readonly IHostApplicationLifetime _lifetime;

        /// <summary>
        /// 创建审计中间件。
        /// </summary>
        public AuditingMiddleware(
            RequestDelegate next,
            ILogger<AuditingMiddleware> logger,
            IHostApplicationLifetime lifetime = null)
        {
            _next = next ?? throw new ArgumentNullException(nameof(next));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _lifetime = lifetime;
        }

        /// <summary>
        /// 执行请求并在退出时保存审计。保存只受独立的超时和宿主停止令牌控制，
        /// 不使用 <see cref="HttpContext.RequestAborted"/>。
        /// </summary>
        public async Task InvokeAsync(HttpContext context, IAuditingManager manager, IOptions<AuditingOptions> optionsAccessor)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            if (manager == null)
            {
                throw new ArgumentNullException(nameof(manager));
            }

            var options = optionsAccessor?.Value ?? new AuditingOptions();
            var isAuthenticated = context.User?.Identity?.IsAuthenticated == true;
            if (!options.IsEnabled || (!isAuthenticated && !options.IsEnabledForAnonymousUsers))
            {
                await _next(context).ConfigureAwait(false);
                return;
            }

            var scope = manager.BeginScope();
            try
            {
                await _next(context).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try
                {
                    scope.AddException(ex);
                }
                catch (Exception auditException)
                {
                    _logger.LogWarning(auditException, "Failed to record an unhandled HTTP exception for auditing.");
                }

                throw;
            }
            finally
            {
                try
                {
                    using (var timeout = new CancellationTokenSource())
                    {
                        if (options.AuditSaveTimeout > TimeSpan.Zero)
                        {
                            timeout.CancelAfter(options.AuditSaveTimeout);
                        }

                        using (var linked = _lifetime == null
                            ? null
                            : CancellationTokenSource.CreateLinkedTokenSource(_lifetime.ApplicationStopping, timeout.Token))
                        {
                            await scope.SaveAsync(linked?.Token ?? timeout.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to save an HTTP request audit record.");
                }
                finally
                {
                    scope.Dispose();
                }
            }
        }
    }
}
