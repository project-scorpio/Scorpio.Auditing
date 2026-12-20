using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Scorpio.Auditing;
using Scorpio.Runtime;

using Shouldly;

using Xunit;

namespace Scorpio.Auditing.Tests
{
    public class CoreAuditingEdgeTests
    {
        [Fact]
        public void Resolver_CoversNullsInterfaceRulesAndInheritedContracts()
        {
            AuditedAttributeResolver.ShouldAudit(null, Method<Plain>(nameof(Plain.Run))).ShouldBeFalse();
            AuditedAttributeResolver.ShouldAudit(typeof(Plain), null).ShouldBeFalse();

            AuditedAttributeResolver.ShouldAudit(typeof(MethodViaInterfaceImpl), Method<MethodViaInterfaceImpl>(nameof(MethodViaInterfaceImpl.Run))).ShouldBeTrue();
            AuditedAttributeResolver.ShouldAudit(typeof(DisabledViaInterfaceImpl), Method<DisabledViaInterfaceImpl>(nameof(DisabledViaInterfaceImpl.Run))).ShouldBeFalse();
            AuditedAttributeResolver.ShouldAudit(typeof(ImplementsDisabledApi), Method<ImplementsDisabledApi>(nameof(ImplementsDisabledApi.Run))).ShouldBeFalse();
            AuditedAttributeResolver.ShouldAudit(typeof(DerivedEnabledImpl), Method<DerivedEnabledImpl>(nameof(DerivedEnabledImpl.Run))).ShouldBeTrue();
            AuditedAttributeResolver.ShouldAudit(typeof(DerivedDisabledImpl), Method<DerivedDisabledImpl>(nameof(DerivedDisabledImpl.Run))).ShouldBeFalse();
            AuditedAttributeResolver.ShouldAudit(typeof(DiamondImpl), Method<DiamondImpl>(nameof(DiamondImpl.Run))).ShouldBeTrue();

            AuditedAttributeResolver.ShouldAudit(typeof(OverrideAudited), typeof(BasePlain).GetMethod(nameof(BasePlain.Run))).ShouldBeTrue();
            AuditedAttributeResolver.ShouldAudit(typeof(OverrideDisabled), typeof(BaseAudited).GetMethod(nameof(BaseAudited.Run))).ShouldBeFalse();

            var externalMethod = typeof(UnrelatedTarget).GetMethod(nameof(UnrelatedTarget.Run));
            AuditedAttributeResolver.ResolveImplementationMethod(null, externalMethod).ShouldBeSameAs(externalMethod);
            AuditedAttributeResolver.ResolveImplementationMethod(typeof(Plain), null).ShouldBeNull();
            AuditedAttributeResolver.ResolveImplementationMethod(typeof(Plain), externalMethod).ShouldBeSameAs(externalMethod);
            AuditedAttributeResolver.ResolveImplementationMethod(typeof(MethodViaInterfaceImpl), typeof(IMethodAuditedOnly).GetMethod(nameof(IMethodAuditedOnly.Run))).DeclaringType.ShouldBe(typeof(MethodViaInterfaceImpl));
        }

        [Fact]
        public void Resolver_MightAudit_InspectsTypesInterfacesAndMethods()
        {
            AuditedAttributeResolver.MightAudit(null).ShouldBeFalse();
            AuditedAttributeResolver.MightAudit(typeof(IMethodAuditedOnly)).ShouldBeFalse();
            AuditedAttributeResolver.MightAudit(typeof(int)).ShouldBeFalse();
            AuditedAttributeResolver.MightAudit(typeof(DayOfWeek)).ShouldBeFalse();
            AuditedAttributeResolver.MightAudit(typeof(ClassAudited)).ShouldBeTrue();
            AuditedAttributeResolver.MightAudit(typeof(EnabledFlag)).ShouldBeTrue();
            AuditedAttributeResolver.MightAudit(typeof(MethodOnlyAudited)).ShouldBeTrue();
            AuditedAttributeResolver.MightAudit(typeof(MethodViaInterfaceImpl)).ShouldBeTrue();
            AuditedAttributeResolver.MightAudit(typeof(Plain)).ShouldBeFalse();
            AuditedAttributeResolver.MightAudit(typeof(ImplementsDisabledApi)).ShouldBeFalse();
        }

        [Fact]
        public void Sanitizer_HandlesNullIgnoredTypesAndDepthLimit()
        {
            AuditValueSanitizer.Sanitize(null, new AuditingOptions(), 0, new HashSet<object>(AuditReferenceEqualityComparer.Instance)).ShouldBeNull();
            Sanitize("hello").ShouldBe("hello");
            Sanitize(DayOfWeek.Friday).ShouldBe(DayOfWeek.Friday);
            Sanitize(new MemoryStream()).ShouldBe(AuditParameterCollector.IgnoredPlaceholder);

            var options = new AuditingOptions();
            options.IgnoredTypes.Insert(0, null);
            options.IgnoredTypes.Add(typeof(GenericIgnoredBase<>));
            Sanitize(new DerivedIgnoredGeneric(), options).ShouldBe(AuditParameterCollector.IgnoredPlaceholder);
            Sanitize(new object(), depth: AuditValueSanitizer.MaxDepth).ShouldBe(AuditParameterCollector.UnserializablePlaceholder);
        }

        [Fact]
        public void Sanitizer_HandlesCyclesDictionariesListsAndFaultingGetters()
        {
            var node = new CycleNode { Name = "root" };
            node.Next = node;

            var direct = (Dictionary<string, object>)Sanitize(node);
            direct["Name"].ShouldBe("root");
            direct["Next"].ShouldBe(AuditParameterCollector.UnserializablePlaceholder);

            var dictionary = new Dictionary<string, object>
            {
                ["name"] = "Alice",
                ["node"] = node,
                ["none"] = null,
            };
            var mapped = (Dictionary<string, object>)Sanitize(dictionary);
            mapped["name"].ShouldBe("Alice");
            mapped["none"].ShouldBeNull();
            var mappedNode = mapped["node"].ShouldBeOfType<Dictionary<string, object>>();
            mappedNode["Name"].ShouldBe("root");
            mappedNode["Next"].ShouldBe(AuditParameterCollector.UnserializablePlaceholder);

            var list = Sanitize(new object[] { 7, "x", null }).ShouldBeOfType<List<object>>();
            list.ShouldBe(new object[] { 7, "x", null });

            var poco = (Dictionary<string, object>)Sanitize(new TrickyPoco());
            poco.Keys.ShouldBe(new[] { "Name", "Broken" }, ignoreOrder: true);
            poco["Name"].ShouldBe("Alice");
            poco["Broken"].ShouldBe(AuditParameterCollector.UnserializablePlaceholder);
        }

        [Fact]
        public void ReferenceComparer_ComparesIdentityAndUsesIdentityHash()
        {
            var first = new object();
            var second = new object();
            AuditReferenceEqualityComparer.Instance.Equals(first, first).ShouldBeTrue();
            AuditReferenceEqualityComparer.Instance.Equals(first, second).ShouldBeFalse();
            AuditReferenceEqualityComparer.Instance.GetHashCode(first).ShouldBe(RuntimeHelpers.GetHashCode(first));
        }

        [Fact]
        public void Collector_HandlesMissingMethodsSensitiveNamesExtraArgumentsAndSerializationFailures()
        {
            var options = new AuditingOptions();
            AuditParameterCollector.Capture(null, null, options, new CapturingSerializer(), NullLogger.Instance)
                .ShouldBe(AuditParameterCollector.UnserializableJson);

            AuditParameterCollector.IsSensitiveName(null, options).ShouldBeFalse();
            AuditParameterCollector.IsSensitiveName(string.Empty, options).ShouldBeFalse();
            AuditParameterCollector.IsSensitiveName("passwordHash", options).ShouldBeTrue();
            AuditParameterCollector.IsSensitiveName("passwordHash", null).ShouldBeFalse();
            options.IgnoredParameterNames.Add(string.Empty);
            AuditParameterCollector.IsSensitiveName("displayName", options).ShouldBeFalse();

            var serializer = new CapturingSerializer();
            var method = Method<CollectorTarget>(nameof(CollectorTarget.One));
            AuditParameterCollector.Capture(method, new object[] { "Alice", "extra" }, options, serializer, NullLogger.Instance)
                .ShouldBe("{}");
            var snapshot = serializer.Last.ShouldBeOfType<Dictionary<string, object>>();
            snapshot.Keys.ShouldBe(new[] { "value", "arg1" }, ignoreOrder: true);
            snapshot["value"].ShouldBe("Alice");
            snapshot["arg1"].ShouldBe("extra");

            var redacting = new CapturingSerializer();
            var secretMethod = Method<CollectorTarget>(nameof(CollectorTarget.Secret));
            AuditParameterCollector.Capture(secretMethod, new object[] { "hunter2" }, options, redacting, NullLogger.Instance)
                .ShouldBe("{}");
            redacting.Last.ShouldBeOfType<Dictionary<string, object>>()["password"].ShouldBe(AuditParameterCollector.RedactedPlaceholder);

            AuditParameterCollector.Capture(method, new object[] { "value" }, options, new FixedSerializer(null), NullLogger.Instance)
                .ShouldBe(AuditParameterCollector.UnserializableJson);
            AuditParameterCollector.Capture(method, new object[] { "value" }, options, new FixedSerializer(string.Empty), NullLogger.Instance)
                .ShouldBe(AuditParameterCollector.UnserializableJson);
            AuditParameterCollector.Capture(method, new object[] { "value" }, options, new ThrowingSerializer(), NullLogger.Instance)
                .ShouldBe(AuditParameterCollector.UnserializableJson);

            var truncate = new AuditingOptions { MaxParameterLength = 0 };
            AuditParameterCollector.Capture(method, new object[] { "value" }, truncate, new FixedSerializer("{}"), NullLogger.Instance)
                .ShouldBe(AuditParameterCollector.TruncatedJson);
            var unlimited = new AuditingOptions { MaxParameterLength = -1 };
            AuditParameterCollector.Capture(method, new object[] { "value" }, unlimited, new FixedSerializer("{}"), NullLogger.Instance)
                .ShouldBe("{}");
        }

        [Fact]
        public async Task LogStore_IsBestEffort_AndWritesExpectedEntry()
        {
            var logger = new RecordingLogger<SimpleLogAuditingStore>();
            var store = new SimpleLogAuditingStore(logger);
            var info = new AuditInfo { ApplicationName = "LogApp" };
            await store.SaveAsync(info);
            var entry = logger.Entries.ShouldHaveSingleItem();
            entry.Level.ShouldBe(LogLevel.Information);
            entry.Message.ShouldContain(info.Id.ToString());
            entry.Message.ShouldContain("LogApp");

            await store.SaveAsync(null);
            await new SimpleLogAuditingStore(null).SaveAsync(info);
            await new SimpleLogAuditingStore(new RecordingLogger<SimpleLogAuditingStore> { ThrowOnLog = true }).SaveAsync(info);
            logger.Entries.Count.ShouldBe(1);
        }

        [Fact]
        public async Task Scope_EdgeInputs_AreRejectedAndFrozenStateIsObservable()
        {
            var harness = new AuditHarness();
            var scope = harness.Manager.BeginScope();
            var concrete = scope.ShouldBeOfType<AuditScope>();
            concrete.IsFrozen.ShouldBeFalse();
            concrete.IsDisposed.ShouldBeFalse();

            Should.Throw<ArgumentNullException>(() => scope.AddAction(null));
            Should.Throw<ArgumentNullException>(() => scope.AddException(null));

            scope.AddAction(new AuditActionInfo { TypeName = "Test", MethodName = "Run" });
            scope.AddException(new InvalidOperationException("first"));
            scope.Info.Exceptions.Count.ShouldBe(1);
            (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Saved);
            concrete.IsFrozen.ShouldBeTrue();

            scope.AddException(new InvalidOperationException("late"));
            scope.Info.Exceptions.Count.ShouldBe(1);
            concrete.ReleaseAmbientHandle().ShouldBeTrue();
            concrete.ReleaseAmbientHandle().ShouldBeFalse();
            scope.Dispose();
            scope.Dispose();
            concrete.IsDisposed.ShouldBeTrue();
            harness.Manager.Current.ShouldBeNull();
        }

        [Fact]
        public async Task ExceptionSnapshots_HandleMissingAndShortMessages()
        {
            var empty = new AuditHarness(new AuditingOptions { ApplicationName = "Empty" });
            using (var scope = empty.Manager.BeginScope())
            {
                scope.AddException(new EmptyMessageException(string.Empty));
                scope.Info.Exceptions.Single().Message.ShouldBe(string.Empty);
            }

            var missing = new AuditHarness(new AuditingOptions { ApplicationName = "Missing" });
            using (var scope = missing.Manager.BeginScope())
            {
                scope.AddException(new EmptyMessageException(null));
                scope.Info.Exceptions.Single().Message.ShouldBeNull();
            }

            var zero = new AuditHarness(new AuditingOptions { ApplicationName = "Zero", MaxExceptionMessageLength = -1 });
            using (var scope = zero.Manager.BeginScope())
            {
                scope.AddException(new Exception("message"));
                scope.Info.Exceptions.Single().Message.ShouldBe(string.Empty);
            }

            var shortLimit = new AuditHarness(new AuditingOptions { ApplicationName = "Short", MaxExceptionMessageLength = 2 });
            using (var scope = shortLimit.Manager.BeginScope())
            {
                scope.AddException(new Exception("message"));
                scope.Info.Exceptions.Single().Message.ShouldBe("..");
            }

            await Task.CompletedTask;
        }

        [Fact]
        public void Manager_ResolvesNamesAndUsersFromFallbackSources()
        {
            AuditingManager.ResolveApplicationName("Configured").ShouldBe("Configured");
            AuditingManager.ResolveApplicationName(null).ShouldNotBeNullOrWhiteSpace();
            AuditingManager.ResolveApplicationName("  ").ShouldNotBeNullOrWhiteSpace();

            var timestamp = DateTimeOffset.UtcNow;
            var claimsPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("sub", "subject-1"),
                new Claim("preferred_username", "carol"),
            }, "test"));
            var claimsInfo = new AuditInfo { StartedAt = timestamp };
            AuditingManager.PopulateUser(claimsInfo, claimsPrincipal);
            claimsInfo.UserId.ShouldBe("subject-1");
            claimsInfo.UserName.ShouldBe("carol");

            var genericInfo = new AuditInfo { StartedAt = timestamp };
            AuditingManager.PopulateUser(genericInfo, new GenericPrincipal(new GenericIdentity("Bob"), Array.Empty<string>()));
            genericInfo.UserName.ShouldBe("Bob");
            genericInfo.UserId.ShouldBeNull();

            AuditingManager.PopulateUser(null, claimsPrincipal);
            AuditingManager.PopulateUser(genericInfo, null);
            AuditingManager.PopulateUser(genericInfo, new NullIdentityPrincipal());
            AuditingManager.PopulateUser(genericInfo, new GenericPrincipal(new GenericIdentity("Bob"), Array.Empty<string>()));
            genericInfo.UserName.ShouldBe("Bob");
        }

        [Fact]
        public void AmbientScopeProviders_RestoreValuesOnDisposeAtMostOnce()
        {
            var provider = new AsyncLocalAuditScopeProvider();
            var first = new StubScope();
            var second = new StubScope();
            var outer = provider.BeginScope("key", first);
            provider.GetValue("key").ShouldBeSameAs(first);
            var inner = provider.BeginScope("key", second);
            inner.Dispose();
            inner.Dispose();
            provider.GetValue("key").ShouldBeSameAs(first);
            outer.Dispose();
            outer.Dispose();
            provider.GetValue("key").ShouldBeNull();

            var one = new object();
            var two = new object();
            var firstHandle = AuditingExecutionScope.Suppress(one);
            AuditingExecutionScope.IsSuppressed(one).ShouldBeTrue();
            AuditingExecutionScope.IsSuppressed(two).ShouldBeFalse();
            AuditingExecutionScope.IsSuppressed(null).ShouldBeFalse();
            var secondHandle = AuditingExecutionScope.Suppress(two);
            AuditingExecutionScope.IsSuppressed(two).ShouldBeTrue();
            secondHandle.Dispose();
            secondHandle.Dispose();
            AuditingExecutionScope.IsSuppressed(one).ShouldBeTrue();
            firstHandle.Dispose();
            firstHandle.Dispose();
            AuditingExecutionScope.IsSuppressed(one).ShouldBeFalse();
        }

        private static object Sanitize(object value, AuditingOptions options = null, int depth = 0)
        {
            return AuditValueSanitizer.Sanitize(value, options ?? new AuditingOptions(), depth, new HashSet<object>(AuditReferenceEqualityComparer.Instance));
        }

        private static MethodInfo Method<T>(string name)
        {
            return typeof(T).GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        }

        private sealed class CapturingSerializer : IAuditSerializer
        {
            public object Last { get; private set; }

            public string Serialize(object value)
            {
                Last = value;
                return "{}";
            }
        }

        private sealed class FixedSerializer : IAuditSerializer
        {
            private readonly string _result;

            public FixedSerializer(string result)
            {
                _result = result;
            }

            public string Serialize(object value)
            {
                return _result;
            }
        }

        private sealed class ThrowingSerializer : IAuditSerializer
        {
            public string Serialize(object value)
            {
                throw new InvalidOperationException("serializer failed");
            }
        }

        private sealed class RecordingLogger<T> : ILogger<T>
        {
            public bool ThrowOnLog { get; set; }

            public List<(LogLevel Level, string Message)> Entries { get; } = new List<(LogLevel Level, string Message)>();

            public IDisposable BeginScope<TState>(TState state)
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return true;
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (ThrowOnLog)
                {
                    throw new InvalidOperationException("logger failed");
                }

                Entries.Add((logLevel, formatter(state, exception)));
            }
        }

        private sealed class AuditHarness
        {
            public AuditHarness(AuditingOptions options = null)
            {
                Options = options ?? new AuditingOptions { ApplicationName = "TestApp" };
                Manager = new AuditingManager(Microsoft.Extensions.Options.Options.Create(Options), new AsyncLocalAuditScopeProvider(),
                    Array.Empty<IAuditContributor>(), new RecordingStore(), new EmptyServiceProvider(), NullLogger<AuditingManager>.Instance);
            }

            public AuditingOptions Options { get; }

            public AuditingManager Manager { get; }
        }

        private sealed class RecordingStore : IAuditingStore
        {
            public List<AuditInfo> Saved { get; } = new List<AuditInfo>();

            public Task SaveAsync(AuditInfo info, CancellationToken cancellationToken = default)
            {
                Saved.Add(info);
                return Task.CompletedTask;
            }
        }

        private sealed class EmptyServiceProvider : IServiceProvider
        {
            public object GetService(Type serviceType)
            {
                return null;
            }
        }

        private sealed class StubScope : IAuditScope
        {
            public AuditInfo Info { get; } = new AuditInfo();

            public void AddAction(AuditActionInfo action)
            {
            }

            public void AddException(Exception exception)
            {
            }

            public Task<AuditSaveResult> SaveAsync(CancellationToken cancellationToken = default)
            {
                return Task.FromResult(AuditSaveResult.Saved);
            }

            public void Dispose()
            {
            }
        }

        private sealed class NullIdentityPrincipal : IPrincipal
        {
            public IIdentity Identity => null;

            public bool IsInRole(string role)
            {
                return false;
            }
        }

        private sealed class EmptyMessageException : Exception
        {
            private readonly string _message;

            public EmptyMessageException(string message)
                : base(message)
            {
                _message = message;
            }

            public override string Message => _message;
        }

        private sealed class CollectorTarget
        {
            public void One(string value)
            {
            }

            public void Secret(string password)
            {
            }
        }

        private sealed class CycleNode
        {
            public string Name { get; set; }

            public CycleNode Next { get; set; }
        }

        private sealed class TrickyPoco
        {
            public string Name { get; set; } = "Alice";

            public string Missing { get; set; }

            public string WriteOnly
            {
                set
                {
                }
            }

            public string Broken => throw new InvalidOperationException("getter failed");

            public string this[int index] => "indexed";
        }

        private class GenericIgnoredBase<T>
        {
        }

        private sealed class DerivedIgnoredGeneric : GenericIgnoredBase<int>
        {
        }

        [Audited]
        private class ClassAudited
        {
            public virtual void Run()
            {
            }
        }

        private class EnabledFlag : IAuditingEnabled
        {
        }

        private class MethodOnlyAudited
        {
            [Audited]
            public virtual void Run()
            {
            }
        }

        private interface IMethodAuditedOnly
        {
            [Audited]
            void Run();
        }

        private class MethodViaInterfaceImpl : IMethodAuditedOnly
        {
            public virtual void Run()
            {
            }
        }

        private interface IMethodDisabledOnly
        {
            [DisableAuditing]
            void Run();
        }

        private class DisabledViaInterfaceImpl : IMethodDisabledOnly
        {
            public virtual void Run()
            {
            }
        }

        [DisableAuditing]
        private interface IDisabledApi
        {
            void Run();
        }

        private class ImplementsDisabledApi : IDisabledApi
        {
            public virtual void Run()
            {
            }
        }

        [Audited]
        private interface IBaseEnabled
        {
        }

        private interface IDerivedEnabled : IBaseEnabled
        {
        }

        private class DerivedEnabledImpl : IDerivedEnabled
        {
            public virtual void Run()
            {
            }
        }

        [DisableAuditing]
        private interface IBaseDisabled
        {
        }

        private interface IDerivedDisabled : IBaseDisabled
        {
        }

        private class DerivedDisabledImpl : IDerivedDisabled
        {
            public virtual void Run()
            {
            }
        }

        [Audited]
        private interface IRootEnabled
        {
        }

        private interface ILeftEnabled : IRootEnabled
        {
        }

        private interface IRightEnabled : IRootEnabled
        {
        }

        private interface IDiamondEnabled : ILeftEnabled, IRightEnabled
        {
        }

        private class DiamondImpl : IDiamondEnabled
        {
            public virtual void Run()
            {
            }
        }

        private class BasePlain
        {
            public virtual void Run()
            {
            }
        }

        private class OverrideAudited : BasePlain
        {
            [Audited]
            public override void Run()
            {
            }
        }

        [Audited]
        private class BaseAudited
        {
            public virtual void Run()
            {
            }
        }

        private class OverrideDisabled : BaseAudited
        {
            [DisableAuditing]
            public override void Run()
            {
            }
        }

        private class UnrelatedTarget
        {
            public void Run()
            {
            }
        }

        private class Plain
        {
            public virtual void Run()
            {
            }
        }
    }
}
