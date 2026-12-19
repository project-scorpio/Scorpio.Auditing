using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Scorpio.Aspects;
using Scorpio.DynamicProxy;
using Scorpio.Runtime;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 在已有审计作用域内，为命中的方法调用记录动作、耗时和异常；不创建作用域，也不自动保存。
    /// </summary>
    public sealed class AuditingInterceptor : IInterceptor
    {
        /// <summary>
        /// 用于与 MVC / Razor Pages 过滤器去重的横切关注点名称。
        /// </summary>
        public const string Concerns = "Scorpio.Auditing";

        private readonly IOptions<AuditingOptions> _options;
        private readonly IAmbientScopeProvider<IAuditScope> _scopeProvider;
        private readonly IAuditSerializer _serializer;
        private readonly ILogger<AuditingInterceptor> _logger;

        /// <summary>
        /// 创建审计拦截器。
        /// </summary>
        public AuditingInterceptor(
            IOptions<AuditingOptions> options,
            IAmbientScopeProvider<IAuditScope> scopeProvider,
            IAuditSerializer serializer,
            ILogger<AuditingInterceptor> logger)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _scopeProvider = scopeProvider ?? throw new ArgumentNullException(nameof(scopeProvider));
            _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <inheritdoc />
        public async Task InterceptAsync(IMethodInvocation invocation)
        {
            if (invocation == null)
            {
                throw new ArgumentNullException(nameof(invocation));
            }

            var options = _options.Value;
            var scope = _scopeProvider.GetValue(AuditingManager.ScopeKey);
            if (scope == null || options == null || !options.IsEnabled)
            {
                await ProceedAsync(invocation).ConfigureAwait(false);
                return;
            }

            var target = invocation.TargetObject;
            try
            {
                if (CrossCuttingConcerns.IsApplied(target, Concerns))
                {
                    await ProceedAsync(invocation).ConfigureAwait(false);
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to inspect applied cross-cutting concerns for auditing; continuing with interception.");
            }

            try
            {
                target = target?.UnProxy() ?? target;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to unwrap the auditing target; using the original target object.");
            }

            if (AuditingExecutionScope.IsSuppressed(target))
            {
                await ProceedAsync(invocation).ConfigureAwait(false);
                return;
            }

            if (target == null || invocation.Method == null || !AuditedAttributeResolver.ShouldAudit(target.GetType(), invocation.Method))
            {
                await ProceedAsync(invocation).ConfigureAwait(false);
                return;
            }

            var method = invocation.Method;
            var targetType = target.GetType();
            var action = new AuditActionInfo
            {
                TypeName = targetType.FullName ?? targetType.Name,
                MethodName = method.Name,
                StartedAt = DateTimeOffset.UtcNow,
            };

            if (options.CaptureParameters)
            {
                try
                {
                    action.Parameters = AuditParameterCollector.Capture(method, invocation.Arguments, options, _serializer, _logger);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to prepare audit parameters for method {MethodName}; using a placeholder.", method.Name);
                    action.Parameters = AuditParameterCollector.UnserializableJson;
                }
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                await ProceedAsync(invocation).ConfigureAwait(false);
                stopwatch.Stop();
                action.ExecutionDuration = stopwatch.Elapsed;
                SafeAddAction(scope, action);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                action.ExecutionDuration = stopwatch.Elapsed;
                SafeAddAction(scope, action);
                try
                {
                    scope.AddException(ex);
                }
                catch (Exception auditException)
                {
                    _logger.LogWarning(auditException, "Failed to record an auditing exception for method {MethodName}.", method.Name);
                }

                throw;
            }
        }

        private void SafeAddAction(IAuditScope scope, AuditActionInfo action)
        {
            try
            {
                scope.AddAction(action);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to record auditing action {TypeName}.{MethodName}.", action.TypeName, action.MethodName);
            }
        }

        private static async Task ProceedAsync(IMethodInvocation invocation)
        {
            var task = invocation.ProceedAsync();
            if (task != null)
            {
                await task.ConfigureAwait(false);
            }
        }
    }
}
