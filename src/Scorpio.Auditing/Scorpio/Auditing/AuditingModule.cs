using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

using Scorpio.Modularity;
using Scorpio.Runtime;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 注册审计作用域管理器、默认存储和代理约定。模块只负责收集动作，应用负责在边界创建作用域并保存。
    /// </summary>
    public sealed class AuditingModule : ScorpioModule
    {
        /// <summary>
        /// 注册仅匹配可能启用审计的类型的动态代理约定。
        /// </summary>
        public override void PreConfigureServices(ConfigureServicesContext context)
        {
            context.AddConventionalRegistrar(new AuditingConventionalRegistrar());
        }

        /// <summary>
        /// 注册序列化器、存储、作用域管理器和拦截器，不覆盖应用已提供的实现。
        /// </summary>
        public override void ConfigureServices(ConfigureServicesContext context)
        {
            context.Services.AddOptions();
            context.Services.TryAddSingleton<IAmbientScopeProvider<IAuditScope>, AsyncLocalAuditScopeProvider>();
            context.Services.TryAddSingleton<IAuditSerializer, JsonAuditSerializer>();
            context.Services.TryAddScoped<IAuditingStore, SimpleLogAuditingStore>();
            context.Services.TryAddScoped<IAuditingManager, AuditingManager>();
            context.Services.TryAddTransient<AuditingInterceptor>();
        }
    }
}
