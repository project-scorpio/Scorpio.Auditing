using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Scorpio.Auditing;
using Scorpio.DynamicProxy;
using Scorpio.Runtime;
using Scorpio.Security;

using Shouldly;

using Xunit;

namespace Scorpio.Auditing.Tests
{
    public class CoreAuditingTests
    {
        [Fact]
        public async Task Scope_SavesOnce_SkipsEmpty_AndIgnoresActionsAfterFreeze()
        {
            var harness = new Harness();
            using (var empty = harness.Manager.BeginScope())
            {
                (await empty.SaveAsync()).ShouldBe(AuditSaveResult.Skipped);
                harness.Store.Saved.Count.ShouldBe(0);
            }

            using (var scope = harness.Manager.BeginScope())
            {
                scope.Info.ApplicationName.ShouldBe("TestApp");
                scope.Info.Id.ShouldNotBe(Guid.Empty);
                scope.AddAction(Action("First", "Run"));
                var saved = await scope.SaveAsync();
                saved.ShouldBe(AuditSaveResult.Saved);
                scope.AddAction(Action("Second", "Late"));
                (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Saved);
                harness.Store.Saved.Count.ShouldBe(1);
                harness.Store.Saved[0].Actions.Count.ShouldBe(1);
                harness.Store.Saved[0].Actions[0].MethodName.ShouldBe("Run");
            }

            harness.Manager.Current.ShouldBeNull();
            harness.Store.Saved.Count.ShouldBe(1);
        }

        [Fact]
        public void Scope_Nesting_RestoresAmbient_AndDisposeDoesNotSave()
        {
            var harness = new Harness();
            var outer = harness.Manager.BeginScope();
            outer.Info.ApplicationName.ShouldBe("TestApp");
            var outerInfo = outer.Info;
            var inner = harness.Manager.BeginScope();
            outer.AddAction(Action("Outer", "Run"));
            inner.AddAction(Action("Inner", "Run"));
            harness.Manager.Current.ShouldBeSameAs(inner);
            inner.Dispose();
            harness.Manager.Current.ShouldBeSameAs(outer);
            inner.Dispose();
            harness.Manager.Current.ShouldBeSameAs(outer);
            outer.Dispose();
            harness.Manager.Current.ShouldBeNull();
            outerInfo.Actions.Count.ShouldBe(1);
            harness.Store.Saved.Count.ShouldBe(0);
        }

        [Fact]
        public async Task Scope_StoreFailure_IsFailed_AndContributorFailureDoesNotStopNextOrStore()
        {
            var failing = new Harness(store: new RecordingStore { Throw = true });
            using (var scope = failing.Manager.BeginScope())
            {
                scope.AddAction(Action("Test", "Run"));
                (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Failed);
            }

            var harness = new Harness(contributors: new IAuditContributor[]
            {
                new DelegateContributor((context, token) =>
                {
                    context.AuditInfo.ExtraProperties["first"] = 1;
                    return Task.CompletedTask;
                }),
                new DelegateContributor((context, token) => throw new InvalidOperationException("boom")),
                new DelegateContributor((context, token) =>
                {
                    context.AuditInfo.ExtraProperties["last"] = 3;
                    return Task.CompletedTask;
                }),
            });
            using (var scope = harness.Manager.BeginScope())
            {
                scope.AddAction(Action("Test", "Run"));
                (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Saved);
            }

            harness.Store.Saved.Single().ExtraProperties.Keys.ShouldBe(new[] { "first", "last" }, ignoreOrder: true);
        }

        [Fact]
        public async Task Scope_TruncatesException_CountsDroppedActions_AndHonorsCancellation()
        {
            var options = new AuditingOptions
            {
                MaxActionsPerScope = 2,
                MaxExceptionMessageLength = 24,
                IncludeStackTrace = false,
            };
            var harness = new Harness(options);
            using (var scope = harness.Manager.BeginScope())
            {
                scope.AddException(new InvalidOperationException(new string('x', 100)));
                scope.AddAction(Action("Test", "One"));
                scope.AddAction(Action("Test", "Two"));
                scope.AddAction(Action("Test", "Three"));
                scope.AddAction(Action("Test", "Four"));
                scope.Info.Actions.Count.ShouldBe(2);
                scope.Info.DroppedActions.ShouldBe(2);
                scope.Info.Exceptions.Single().StackTrace.ShouldBeNull();
                scope.Info.Exceptions.Single().Message.EndsWith("...[TRUNCATED]", StringComparison.Ordinal).ShouldBeTrue();
                scope.Info.Exceptions.Single().Message.Length.ShouldBeLessThanOrEqualTo(24);
                using var canceled = new CancellationTokenSource();
                canceled.Cancel();
                (await scope.SaveAsync(canceled.Token)).ShouldBe(AuditSaveResult.Canceled);
                harness.Store.Saved.Count.ShouldBe(0);
            }
        }

        [Fact]
        public async Task Scope_ConcurrentAdds_DoNotLoseActions()
        {
            var harness = new Harness(new AuditingOptions { MaxActionsPerScope = 500 });
            using var scope = harness.Manager.BeginScope();
            await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Task.Run(() => scope.AddAction(Action("Test", "Run")))));
            scope.Info.Actions.Count.ShouldBe(200);
            (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Saved);
            harness.Store.Saved.Single().Actions.Count.ShouldBe(200);
        }

        [Fact]
        public void Manager_PopulatesUserFromAuthenticatedClaimsPrincipal()
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "user-42"),
                new Claim("sub", "other"),
                new Claim(ClaimTypes.Name, "Alice"),
            }, "test"));
            var harness = new Harness(new AuditingOptions { ApplicationName = "App" }, principal: principal);
            using var scope = harness.Manager.BeginScope();
            scope.Info.UserId.ShouldBe("user-42");
            scope.Info.UserName.ShouldBe("Alice");
            scope.Info.ImpersonatorUserId.ShouldBeNull();

            var anonymous = new Harness(new AuditingOptions(), principal: new ClaimsPrincipal(new ClaimsIdentity()));
            using var anonScope = anonymous.Manager.BeginScope();
            anonScope.Info.UserId.ShouldBeNull();
            anonScope.Info.UserName.ShouldBeNull();
        }

        [Fact]
        public void Resolver_RespectsMethodDisableOverClassAndInterfaceAudited()
        {
            AuditedAttributeResolver.ShouldAudit(typeof(ClassAudited), Method<ClassAudited>(nameof(ClassAudited.Run))).ShouldBeTrue();
            AuditedAttributeResolver.ShouldAudit(typeof(ClassAudited), Method<ClassAudited>(nameof(ClassAudited.Skip))).ShouldBeFalse();
            AuditedAttributeResolver.ShouldAudit(typeof(InterfaceImpl), Method<InterfaceImpl>(nameof(InterfaceImpl.Run))).ShouldBeTrue();
            AuditedAttributeResolver.ShouldAudit(typeof(DisabledClass), Method<DisabledClass>(nameof(DisabledClass.Run))).ShouldBeFalse();
            AuditedAttributeResolver.ShouldAudit(typeof(Plain), Method<Plain>(nameof(Plain.Run))).ShouldBeFalse();
        }

        [Fact]
        public async Task Interceptor_RecordsSuccess_AndCapturesOnlyWhenEnabled()
        {
            var harness = new Harness(new AuditingOptions { CaptureParameters = false });
            var target = new AuditedService();
            using (var scope = harness.Manager.BeginScope())
            {
                var interceptor = harness.CreateInterceptor(optionsStore: null);
                var invocation = new FakeInvocation(target, Method<AuditedService>(nameof(AuditedService.DoSomething)), new object[] { "Alice", "topsecret" });
                await interceptor.InterceptAsync(invocation);
                scope.Info.Actions.Single().TypeName.ShouldBe(typeof(AuditedService).FullName);
                scope.Info.Actions.Single().MethodName.ShouldBe(nameof(AuditedService.DoSomething));
                scope.Info.Actions.Single().Parameters.ShouldBeNull();
                invocation.ProceedCount.ShouldBe(1);
                (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Saved);
            }

            var capture = new Harness(new AuditingOptions { CaptureParameters = true, MaxParameterLength = 4096 });
            using (var scope = capture.Manager.BeginScope())
            {
                var invocation = new FakeInvocation(target, Method<AuditedService>(nameof(AuditedService.DoSomething)), new object[] { "Alice", "topsecret" });
                await capture.CreateInterceptor().InterceptAsync(invocation);
                var parameters = scope.Info.Actions.Single().Parameters;
                parameters.ShouldNotBeNull();
                parameters.ShouldNotContain("topsecret");
                parameters.ShouldContain("Alice");
                parameters.ShouldContain("[REDACTED]");
            }
        }

        [Fact]
        public async Task Interceptor_RecordsExceptionSnapshot_ThenRethrows()
        {
            var harness = new Harness(new AuditingOptions { IncludeStackTrace = true });
            var target = new ThrowingAuditedService();
            using (var scope = harness.Manager.BeginScope())
            {
                var invocation = new FakeInvocation(target, Method<ThrowingAuditedService>(nameof(ThrowingAuditedService.Fail)), Array.Empty<object>(), () => throw new InvalidOperationException("business failure"));
                (await Should.ThrowAsync<InvalidOperationException>(() => harness.CreateInterceptor().InterceptAsync(invocation))).Message.ShouldBe("business failure");
                scope.Info.Actions.Single().MethodName.ShouldBe(nameof(ThrowingAuditedService.Fail));
                scope.Info.Exceptions.Single().TypeName.ShouldBe(typeof(InvalidOperationException).FullName);
                scope.Info.Exceptions.Single().Message.ShouldBe("business failure");
                (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Saved);
            }
        }

        [Fact]
        public async Task Interceptor_WithoutScope_JustProceeds()
        {
            var harness = new Harness();
            var invocation = new FakeInvocation(new AuditedService(), Method<AuditedService>(nameof(AuditedService.DoSomething)), new object[] { "Alice", "secret" });
            await harness.CreateInterceptor().InterceptAsync(invocation);
            invocation.ProceedCount.ShouldBe(1);
            harness.Store.Saved.Count.ShouldBe(0);
        }

        private static AuditActionInfo Action(string type, string method)
        {
            return new AuditActionInfo { TypeName = type, MethodName = method, StartedAt = DateTimeOffset.UtcNow };
        }

        private static MethodInfo Method<T>(string name)
        {
            return typeof(T).GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
        }

        private sealed class Harness
        {
            internal Harness(AuditingOptions options = null, IEnumerable<IAuditContributor> contributors = null, IPrincipal principal = null, RecordingStore store = null)
            {
                Options = options ?? new AuditingOptions { ApplicationName = "TestApp" };
                if (string.IsNullOrEmpty(Options.ApplicationName))
                {
                    Options.ApplicationName = "TestApp";
                }

                Store = store ?? new RecordingStore();
                Provider = new RecordingAmbientProvider();
                Manager = new AuditingManager(Microsoft.Extensions.Options.Options.Create(Options), Provider, contributors ?? Array.Empty<IAuditContributor>(), Store,
                    new EmptyServiceProvider(), NullLogger<AuditingManager>.Instance, principal == null ? null : new FixedPrincipalAccessor(principal));
            }

            internal AuditingOptions Options { get; }

            internal RecordingStore Store { get; }

            internal RecordingAmbientProvider Provider { get; }

            internal AuditingManager Manager { get; }

            internal AuditingInterceptor CreateInterceptor(IOptions<AuditingOptions> optionsStore = null)
            {
                return new AuditingInterceptor(Microsoft.Extensions.Options.Options.Create(Options), Provider, new JsonAuditSerializer(), NullLogger<AuditingInterceptor>.Instance);
            }
        }

        private sealed class RecordingStore : IAuditingStore
        {
            internal bool Throw { get; set; }

            internal List<AuditInfo> Saved { get; } = new List<AuditInfo>();

            public Task SaveAsync(AuditInfo info, CancellationToken cancellationToken = default)
            {
                if (Throw)
                {
                    throw new InvalidOperationException("store down");
                }

                Saved.Add(info);
                return Task.CompletedTask;
            }
        }

        private sealed class RecordingAmbientProvider : IAmbientScopeProvider<IAuditScope>
        {
            private readonly List<KeyValuePair<string, IAuditScope>> _scopes = new List<KeyValuePair<string, IAuditScope>>();

            public IAuditScope GetValue(string contextKey)
            {
                return _scopes.Count == 0 ? null : _scopes[_scopes.Count - 1].Value;
            }

            public IDisposable BeginScope(string contextKey, IAuditScope value)
            {
                _scopes.Add(new KeyValuePair<string, IAuditScope>(contextKey, value));
                return new Pop(this, value);
            }

            private sealed class Pop : IDisposable
            {
                private readonly RecordingAmbientProvider _owner;
                private readonly IAuditScope _value;

                public Pop(RecordingAmbientProvider owner, IAuditScope value)
                {
                    _owner = owner;
                    _value = value;
                }

                public void Dispose()
                {
                    for (var i = _owner._scopes.Count - 1; i >= 0; i--)
                    {
                        if (ReferenceEquals(_owner._scopes[i].Value, _value))
                        {
                            _owner._scopes.RemoveAt(i);
                            break;
                        }
                    }
                }
            }
        }

        private sealed class DelegateContributor : IAuditContributor
        {
            private readonly Func<AuditContributionContext, CancellationToken, Task> _callback;

            public DelegateContributor(Func<AuditContributionContext, CancellationToken, Task> callback)
            {
                _callback = callback;
            }

            public Task ContributeAsync(AuditContributionContext context, CancellationToken cancellationToken = default)
            {
                return _callback(context, cancellationToken);
            }
        }

        private sealed class FakeInvocation : IMethodInvocation
        {
            private readonly Func<Task> _proceed;

            public FakeInvocation(object target, MethodInfo method, object[] arguments, Func<Task> proceed = null)
            {
                TargetObject = target;
                Method = method;
                Arguments = arguments;
                _proceed = proceed ?? (() => Task.CompletedTask);
                ArgumentsDictionary = method.GetParameters().Select((p, i) => new { p.Name, Value = arguments[i] })
                    .ToDictionary(item => item.Name, item => item.Value);
            }

            public object[] Arguments { get; }

            public IReadOnlyDictionary<string, object> ArgumentsDictionary { get; }

            public Type[] GenericArguments { get; } = Array.Empty<Type>();

            public object TargetObject { get; }

            public MethodInfo Method { get; }

            public object ReturnValue { get; set; }

            public int ProceedCount { get; private set; }

            public async Task ProceedAsync()
            {
                ProceedCount++;
                await _proceed();
            }
        }

        private sealed class EmptyServiceProvider : IServiceProvider
        {
            public object GetService(Type serviceType)
            {
                return null;
            }
        }

        private sealed class FixedPrincipalAccessor : ICurrentPrincipalAccessor
        {
            public FixedPrincipalAccessor(IPrincipal principal)
            {
                Principal = principal;
            }

            public IPrincipal Principal { get; }
        }

        [Audited]
        private class ClassAudited
        {
            public virtual void Run() { }

            [DisableAuditing]
            public virtual void Skip() { }
        }

        [DisableAuditing]
        private class DisabledClass
        {
            public virtual void Run() { }
        }

        private class Plain
        {
            public virtual void Run() { }
        }

        [Audited]
        private interface IAuditedApi
        {
            void Run();
        }

        private class InterfaceImpl : IAuditedApi
        {
            public void Run() { }
        }

        [Audited]
        private class AuditedService
        {
            public virtual void DoSomething(string name, string password) { }
        }

        [Audited]
        private class ThrowingAuditedService
        {
            public virtual void Fail() { }
        }
    }
}
