using System;
using System.Security.Principal;

using Microsoft.AspNetCore.Http;

using Scorpio.Security;

namespace Scorpio.AspNetCore.Auditing
{
    /// <summary>
    /// 从当前 <see cref="HttpContext"/> 的 <see cref="HttpContext.User"/> 读取主体。
    /// </summary>
    public sealed class HttpContextCurrentPrincipalAccessor : ICurrentPrincipalAccessor
    {
        private readonly IHttpContextAccessor _httpContextAccessor;

        /// <summary>
        /// 创建基于 HTTP 上下文的当前主体访问器。
        /// </summary>
        public HttpContextCurrentPrincipalAccessor(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        }

        /// <inheritdoc />
        public IPrincipal Principal => _httpContextAccessor.HttpContext?.User;
    }
}
