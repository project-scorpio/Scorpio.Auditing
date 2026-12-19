using System;
using System.Diagnostics;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Scorpio.Aspects;
using Scorpio.Auditing;

namespace Scorpio.AspNetCore.Auditing
{
    /// <summary>
    /// 为带 <see cref="AuditedAttribute"/> 的 MVC 控制器动作记录一条入口动作。
    /// 同一目标上的拦截器不会重复记录；未处理的异常留给 <see cref="AuditingMiddleware"/> 记录。
    /// </summary>
    public sealed class AuditingActionFilter : IAsyncActionFilter
    {
        private readonly IAuditingManager _manager;
        private readonly IOptions<AuditingOptions> _options;
        private readonly IAuditSerializer _serializer;
        private readonly ILogger<AuditingActionFilter> _logger;

        /// <summary>
        /// 创建 MVC 审计过滤器。
        /// </summary>
        public AuditingActionFilter(
            IAuditingManager manager,
            IOptions<AuditingOptions> options,
            IAuditSerializer serializer,
            ILogger<AuditingActionFilter> logger)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <inheritdoc />
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var options = _options.Value;
            var scope = _manager.Current;
            if (scope == null || options == null || !options.IsEnabled
                || !(context.ActionDescriptor is ControllerActionDescriptor descriptor)
                || context.Controller == null)
            {
                await next().ConfigureAwait(false);
                return;
            }

            var target = AuditingFilterHelpers.Unwrap(context.Controller);
            var method = descriptor.MethodInfo;
            if (target == null || method == null || !AuditedAttributeResolver.ShouldAudit(target.GetType(), method))
            {
                await next().ConfigureAwait(false);
                return;
            }

            var action = AuditingFilterHelpers.CreateAction(target, method, context.ActionArguments, options, _serializer, _logger);
            var stopwatch = Stopwatch.StartNew();
            using (CrossCuttingConcerns.Applying(context.Controller, AuditingInterceptor.Concerns))
            using (AuditingExecutionScope.Suppress(target))
            {
                try
                {
                    var executed = await next().ConfigureAwait(false);
                    stopwatch.Stop();
                    action.ExecutionDuration = stopwatch.Elapsed;
                    AuditingFilterHelpers.SafeAddAction(scope, action, _logger);
                    if (executed.Exception != null && executed.ExceptionHandled)
                    {
                        AuditingFilterHelpers.SafeAddException(scope, executed.Exception, _logger);
                    }
                }
                catch
                {
                    stopwatch.Stop();
                    action.ExecutionDuration = stopwatch.Elapsed;
                    AuditingFilterHelpers.SafeAddAction(scope, action, _logger);
                    throw;
                }
            }
        }
    }
}
