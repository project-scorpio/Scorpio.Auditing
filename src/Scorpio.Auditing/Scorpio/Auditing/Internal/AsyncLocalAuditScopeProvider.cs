using System;
using System.Threading;

using Scorpio.Runtime;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 不依赖 Scorpio 内核的独立注册场景使用的异步本地作用域提供程序。
    /// </summary>
    internal sealed class AsyncLocalAuditScopeProvider : IAmbientScopeProvider<IAuditScope>
    {
        private readonly AsyncLocal<IAuditScope> _current = new AsyncLocal<IAuditScope>();

        public IAuditScope GetValue(string contextKey)
        {
            return _current.Value;
        }

        public IDisposable BeginScope(string contextKey, IAuditScope value)
        {
            var previous = _current.Value;
            _current.Value = value;
            return new Restore(this, previous);
        }

        private sealed class Restore : IDisposable
        {
            private readonly AsyncLocalAuditScopeProvider _owner;
            private readonly IAuditScope _previous;
            private bool _disposed;

            internal Restore(AsyncLocalAuditScopeProvider owner, IAuditScope previous)
            {
                _owner = owner;
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _owner._current.Value = _previous;
            }
        }
    }
}
