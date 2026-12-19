using Scorpio.Conventional;
using Scorpio.DynamicProxy;

namespace Scorpio.Auditing
{
    internal sealed class AuditingConventionalRegistrar : IConventionalRegistrar
    {
        public void Register(IConventionalRegistrationContext context)
        {
            context.RegisterConventionalInterceptor(config =>
            {
                config
                    .Where(type => AuditedAttributeResolver.MightAudit(type))
                    .Intercept<AuditingInterceptor>();
            });
        }
    }
}
