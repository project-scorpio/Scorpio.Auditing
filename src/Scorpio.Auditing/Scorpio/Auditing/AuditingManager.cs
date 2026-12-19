using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Security.Principal;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Scorpio.Runtime;
using Scorpio.Security;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 基于 <see cref="IAmbientScopeProvider{T}"/> 的审计作用域管理器。
    /// </summary>
    public sealed class AuditingManager : IAuditingManager
    {
        internal const string ScopeKey = "Scorpio.Auditing.Scope";

        private readonly IOptions<AuditingOptions> _options;
        private readonly IAmbientScopeProvider<IAuditScope> _ambientScopeProvider;
        private readonly IEnumerable<IAuditContributor> _contributors;
        private readonly IAuditingStore _store;
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<AuditingManager> _logger;
        private readonly ICurrentPrincipalAccessor _principalAccessor;

        /// <summary>
        /// 创建作用域管理器。
        /// </summary>
        public AuditingManager(
            IOptions<AuditingOptions> options,
            IAmbientScopeProvider<IAuditScope> ambientScopeProvider,
            IEnumerable<IAuditContributor> contributors,
            IAuditingStore store,
            IServiceProvider serviceProvider,
            ILogger<AuditingManager> logger,
            ICurrentPrincipalAccessor principalAccessor = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _ambientScopeProvider = ambientScopeProvider ?? throw new ArgumentNullException(nameof(ambientScopeProvider));
            _contributors = contributors ?? throw new ArgumentNullException(nameof(contributors));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _principalAccessor = principalAccessor;
        }

        /// <inheritdoc />
        public IAuditScope Current => _ambientScopeProvider.GetValue(ScopeKey);

        /// <inheritdoc />
        public IAuditScope BeginScope()
        {
            var options = _options.Value ?? new AuditingOptions();
            var info = new AuditInfo
            {
                Id = Guid.NewGuid(),
                ApplicationName = ResolveApplicationName(options.ApplicationName),
                StartedAt = DateTimeOffset.UtcNow,
            };
            PopulateUser(info, _principalAccessor?.Principal);
            var scope = new AuditScope(this, options, info, _contributors, _store, _serviceProvider, _logger);
            scope.AttachAmbient(_ambientScopeProvider.BeginScope(ScopeKey, scope));
            return scope;
        }

        internal void CleanupAmbient()
        {
            // Normally the ambient scope itself is on top. If an outer scope was disposed
            // before an inner one, releasing the inner scope restores a disposed outer scope;
            // peel those stale scopes as well without saving anything.
            for (var i = 0; i < 100000; i++)
            {
                if (!(_ambientScopeProvider.GetValue(ScopeKey) is AuditScope top) || !top.IsDisposed)
                {
                    return;
                }

                try
                {
                    if (!top.ReleaseAmbientHandle())
                    {
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to release an ambient auditing scope.");
                    return;
                }
            }
        }

        internal static string ResolveApplicationName(string configuredName)
        {
            if (!string.IsNullOrWhiteSpace(configuredName))
            {
                return configuredName;
            }

            try
            {
                var entryName = Assembly.GetEntryAssembly()?.GetName().Name;
                if (!string.IsNullOrWhiteSpace(entryName))
                {
                    return entryName;
                }
            }
            catch
            {
                // Fall through to the AppDomain name.
            }

            return AppDomain.CurrentDomain.FriendlyName;
        }

        internal static void PopulateUser(AuditInfo info, IPrincipal principal)
        {
            if (info == null || principal == null || principal.Identity == null || !principal.Identity.IsAuthenticated)
            {
                return;
            }

            var identity = principal.Identity;
            info.UserName = identity.Name;
            if (principal is ClaimsPrincipal claimsPrincipal)
            {
                var claims = claimsPrincipal.Claims.ToList();
                info.UserId = claims.FirstOrDefault(claim => claim.Type == ClaimTypes.NameIdentifier || claim.Type == "sub")?.Value;
                if (string.IsNullOrEmpty(info.UserName))
                {
                    info.UserName = claims.FirstOrDefault(claim => claim.Type == ClaimTypes.Name || claim.Type == "name" || claim.Type == "preferred_username")?.Value;
                }
            }
        }
    }
}
