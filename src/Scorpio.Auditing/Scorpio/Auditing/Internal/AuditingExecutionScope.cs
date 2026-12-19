using System;
using System.Threading;

namespace Scorpio.Auditing
{
    /// <summary>
    /// 在 MVC / Razor Pages 过滤器接管入口时，抑制同一目标对象上的拦截器重复记录。
    /// 仅抑制当前异步调用链中的同一实例，不会屏蔽其他服务。
    /// </summary>
    internal static class AuditingExecutionScope
    {
        private static readonly AsyncLocal<object> _suppressedTarget = new AsyncLocal<object>();

        internal static IDisposable Suppress(object target)
        {
            var previous = _suppressedTarget.Value;
            _suppressedTarget.Value = target;
            return new Restore(previous);
        }

        internal static bool IsSuppressed(object target)
        {
            return target != null && ReferenceEquals(_suppressedTarget.Value, target);
        }

        private sealed class Restore : IDisposable
        {
            private readonly object _previous;
            private bool _disposed;

            internal Restore(object previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _suppressedTarget.Value = _previous;
            }
        }
    }
}
