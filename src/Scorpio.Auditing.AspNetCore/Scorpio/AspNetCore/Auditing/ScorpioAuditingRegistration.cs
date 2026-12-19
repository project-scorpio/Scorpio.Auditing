using System;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Scorpio.AspNetCore.Auditing;
using Scorpio.Auditing;
using Scorpio.Runtime;
using Scorpio.Security;

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>
    /// ASP.NET Core 审计适配器的服务注册扩展。
    /// </summary>
    public static class ScorpioAuditingServiceCollectionExtensions
    {
        /// <summary>
        /// 注册审计核心服务、HTTP 用户访问器和 ASP.NET Core 集成。
        /// 应在 <c>AddControllers</c> 前或任意时刻调用；可重复调用。
        /// </summary>
        public static IServiceCollection AddScorpioAuditing(this IServiceCollection services, Action<AuditingOptions> configure = null)
        {
            if (services == null)
            {
                throw new ArgumentNullException(nameof(services));
            }

            services.AddLogging();
            services.AddOptions();
            if (configure != null)
            {
                services.Configure(configure);
            }

            services.AddHttpContextAccessor();
            services.TryAddSingleton<IAuditSerializer, JsonAuditSerializer>();
            services.TryAddScoped<IAuditingStore, SimpleLogAuditingStore>();
            services.TryAddSingleton<IAmbientScopeProvider<IAuditScope>, AsyncLocalAuditScopeProvider>();
            services.TryAddScoped<IAuditingManager, AuditingManager>();
            services.TryAddTransient<AuditingInterceptor>();
            services.TryAddTransient<AuditingActionFilter>();
            services.TryAddTransient<AuditingPageFilter>();

            // 审计记录必须使用 HTTP 请求的主体，而不是线程静态主体。
            services.RemoveAll<ICurrentPrincipalAccessor>();
            services.AddScoped<ICurrentPrincipalAccessor, HttpContextCurrentPrincipalAccessor>();
            return services;
        }

        /// <summary>
        /// 注册 MVC 全局审计动作过滤器；仅记录带 [Audited] 的动作。
        /// </summary>
        public static IServiceCollection AddAuditingMvc(this IServiceCollection services)
        {
            if (services == null)
            {
                throw new ArgumentNullException(nameof(services));
            }

            services.TryAddTransient<AuditingActionFilter>();
            services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, ConfigureAuditingMvcOptions>());
            return services;
        }

        /// <summary>
        /// 注册 Razor Pages 全局审计处理程序过滤器；仅记录带 [Audited] 的处理程序。
        /// </summary>
        public static IServiceCollection AddAuditingRazorPages(this IServiceCollection services)
        {
            if (services == null)
            {
                throw new ArgumentNullException(nameof(services));
            }

            services.TryAddTransient<AuditingPageFilter>();
            services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, ConfigureAuditingRazorPagesOptions>());
            return services;
        }
    }

    internal sealed class ConfigureAuditingMvcOptions : IConfigureOptions<MvcOptions>
    {
        public void Configure(MvcOptions options)
        {
            options.Filters.AddService<AuditingActionFilter>(order: -2000);
        }
    }

    internal sealed class ConfigureAuditingRazorPagesOptions : IConfigureOptions<MvcOptions>
    {
        public void Configure(MvcOptions options)
        {
            options.Filters.AddService<AuditingPageFilter>(order: -2000);
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    /// <summary>
    /// ASP.NET Core 审计中间件注册扩展。
    /// </summary>
    public static class ScorpioAuditingApplicationBuilderExtensions
    {
        /// <summary>
        /// 启用请求级审计。应放在 <c>UseAuthentication</c> 之后、<c>UseAuthorization</c> 之前，
        /// 并放在希望记录其未处理异常的位置之内。
        /// </summary>
        public static IApplicationBuilder UseScorpioAuditing(this IApplicationBuilder app)
        {
            if (app == null)
            {
                throw new ArgumentNullException(nameof(app));
            }

            return app.UseMiddleware<AuditingMiddleware>();
        }
    }
}
