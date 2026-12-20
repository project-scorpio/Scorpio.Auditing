using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Scorpio.Auditing;
using Scorpio.Aspects;
using Scorpio.DynamicProxy;
using Scorpio.Modularity;
using Scorpio.Runtime;

using Shouldly;

using Xunit;

namespace Scorpio.Auditing.Tests
{
    public class CoreAuditingCoverageTests
    {
        [Fact]
        public void Sanitizer_UsesDefaults_WhenOptionsAreNull()
        {
            var value = new CoverageSample { Name = "coverage" };

            var result = AuditValueSanitizer.Sanitize(value, null, 0,
                new HashSet<object>(AuditReferenceEqualityComparer.Instance));

            var values = result.ShouldBeOfType<Dictionary<string, object>>();
            values["Name"].ShouldBe("coverage");
        }

        [Fact]
        public void Collector_UsesPlaceholder_WhenASingleParameterCannotBeEnumerated()
        {
            var logger = new RecordingLogger<object>();
            var serializer = new RecordingSerializer();
            var method = Method<ParameterTarget>(nameof(ParameterTarget.Accept));
            var options = new AuditingOptions
            {
                ApplicationName = "Coverage",
                IsEnabled = true,
                CaptureParameters = true,
            };

            var result = AuditParameterCollector.Capture(method, new object[] { new ThrowingEnumerable() },
                options, serializer, logger);

            result.ShouldBe("{}");
            var snapshot = serializer.Last.ShouldBeOfType<Dictionary<string, object>>();
            snapshot["value"].ShouldBe(AuditParameterCollector.UnserializablePlaceholder);
            logger.Entries.ShouldContain(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("Failed to prepare audit parameter value"));
        }

        [Fact]
        public async Task Interceptor_ContinuesAndLogs_WhenTheScopeRejectsAnAction()
        {
            var logger = new RecordingLogger<AuditingInterceptor>();
            var provider = new ProbeAmbientProvider
            {
                Current = new RejectingScope(),
            };
            var interceptor = new AuditingInterceptor(
                Microsoft.Extensions.Options.Options.Create(new AuditingOptions { ApplicationName = "Coverage", IsEnabled = true }),
                provider,
                new JsonAuditSerializer(),
                logger);
            var target = new CoverageAuditedTarget();
            var invocation = new ProbeInvocation(target, Method<CoverageAuditedTarget>(nameof(CoverageAuditedTarget.Work)));

            await interceptor.InterceptAsync(invocation);

            invocation.ProceedCount.ShouldBe(1);
            logger.Entries.ShouldContain(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("Failed to record auditing action"));
        }

        [Fact]
        public void CleanupAmbient_Stops_WhenTheDisposedScopeAlreadyReleasedItsHandle()
        {
            var logger = new RecordingLogger<AuditingManager>();
            var provider = new ProbeAmbientProvider();
            var manager = CreateManager(provider, logger);
            var scope = manager.BeginScope();
            var concrete = scope.ShouldBeOfType<AuditScope>();

            concrete.ReleaseAmbientHandle().ShouldBeTrue();
            Should.NotThrow(() => scope.Dispose());

            manager.Current.ShouldBeSameAs(scope);
            logger.Entries.ShouldBeEmpty();
        }

        [Fact]
        public void CleanupAmbient_LogsAndReturns_WhenReleasingTheHandleThrows()
        {
            var logger = new RecordingLogger<AuditingManager>();
            var provider = new ProbeAmbientProvider
            {
                HandleFactory = () => new ThrowingDisposable(),
            };
            var manager = CreateManager(provider, logger);
            var scope = manager.BeginScope();

            Should.NotThrow(() => scope.Dispose());

            logger.Entries.ShouldContain(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("Failed to release an ambient auditing scope"));
        }

        [Fact]
        public void Resolver_FallsBackToTheInterfaceMethod_WhenTheTargetDoesNotImplementIt()
        {
            var interfaceMethod = typeof(ICoverageUnused).GetMethod(nameof(ICoverageUnused.Missing));

            var implementation = AuditedAttributeResolver.ResolveImplementationMethod(typeof(CoveragePlainWithInterface), interfaceMethod);
            var shouldAudit = AuditedAttributeResolver.ShouldAudit(typeof(CoveragePlainWithInterface), interfaceMethod);

            implementation.ShouldBeSameAs(interfaceMethod);
            shouldAudit.ShouldBeFalse();
        }

        [Fact]
        public void Module_ConfiguresDefaults_AndTheConventionalRegistrarFiltersAuditableTypes()
        {
            var services = new ServiceCollection();
            var recorder = new RecordingProxyConventionalAction();
            services.AddSingleton<IProxyConventionalAction>(recorder);
            var context = new TestConfigureServicesContext(services, new ConfigurationBuilder().Build());
            var module = new AuditingModule();

            module.PreConfigureServices(context);
            module.ConfigureServices(context);
            module.ConfigureServices(context);
            services.RegisterAssemblyByConvention(typeof(CoreAuditingCoverageTests).Assembly);

            services.Count(descriptor => descriptor.ServiceType == typeof(IAmbientScopeProvider<IAuditScope>)).ShouldBe(1);
            services.Count(descriptor => descriptor.ServiceType == typeof(IAuditSerializer)).ShouldBe(1);
            services.Count(descriptor => descriptor.ServiceType == typeof(IAuditingStore)).ShouldBe(1);
            services.Count(descriptor => descriptor.ServiceType == typeof(IAuditingManager)).ShouldBe(1);
            services.Count(descriptor => descriptor.ServiceType == typeof(AuditingInterceptor)).ShouldBe(1);
            recorder.TypePredicate.ShouldNotBeNull();
            recorder.TypePredicate(typeof(CoverageAuditedTarget)).ShouldBeTrue();
            recorder.TypePredicate(typeof(CoveragePlainTarget)).ShouldBeFalse();
        }

        [Fact]
        public void Constructors_ValidateDependencies()
        {
            var options = Microsoft.Extensions.Options.Options.Create(new AuditingOptions());
            var provider = new ProbeAmbientProvider();
            var contributors = Array.Empty<IAuditContributor>();
            var store = new NoopAuditStore();
            var services = new EmptyServiceProvider();
            var info = new AuditInfo();

            RejectsNull(() => new AuditingInterceptor(null, provider, new JsonAuditSerializer(), NullLogger<AuditingInterceptor>.Instance));
            RejectsNull(() => new AuditingInterceptor(options, null, new JsonAuditSerializer(), NullLogger<AuditingInterceptor>.Instance));
            RejectsNull(() => new AuditingInterceptor(options, provider, null, NullLogger<AuditingInterceptor>.Instance));
            RejectsNull(() => new AuditingInterceptor(options, provider, new JsonAuditSerializer(), null));

            RejectsNull(() => new AuditingManager(null, provider, contributors, store, services, NullLogger<AuditingManager>.Instance));
            RejectsNull(() => new AuditingManager(options, null, contributors, store, services, NullLogger<AuditingManager>.Instance));
            RejectsNull(() => new AuditingManager(options, provider, null, store, services, NullLogger<AuditingManager>.Instance));
            RejectsNull(() => new AuditingManager(options, provider, contributors, null, services, NullLogger<AuditingManager>.Instance));
            RejectsNull(() => new AuditingManager(options, provider, contributors, store, null, NullLogger<AuditingManager>.Instance));
            RejectsNull(() => new AuditingManager(options, provider, contributors, store, services, null));

            RejectsNull(() => new AuditContributionContext(null, info));
            RejectsNull(() => new AuditContributionContext(services, null));

            var manager = CreateManager(provider, NullLogger<AuditingManager>.Instance);
            var defaults = new AuditScope(manager, null, info, null, store, services, NullLogger.Instance);
            defaults.Info.ShouldBeSameAs(info);
            RejectsNull(() => new AuditScope(manager, new AuditingOptions(), null, contributors, store, services, NullLogger.Instance));
            RejectsNull(() => new AuditScope(null, new AuditingOptions(), info, contributors, store, services, NullLogger.Instance));
            RejectsNull(() => new AuditScope(manager, new AuditingOptions(), info, contributors, null, services, NullLogger.Instance));
            RejectsNull(() => new AuditScope(manager, new AuditingOptions(), info, contributors, store, null, NullLogger.Instance));
            RejectsNull(() => new AuditScope(manager, new AuditingOptions(), info, contributors, store, services, null));
        }

        [Fact]
        public void Scope_RejectsNullAmbientHandle()
        {
            var manager = CreateManager(new ProbeAmbientProvider(), NullLogger<AuditingManager>.Instance);
            var scope = new AuditScope(manager, new AuditingOptions(), new AuditInfo(),
                Array.Empty<IAuditContributor>(), new NoopAuditStore(), new EmptyServiceProvider(), NullLogger.Instance);

            RejectsNull(() => scope.AttachAmbient(null));
        }

        [Fact]
        public void Manager_FallsBackToDefaults_WhenOptionsValueIsNull()
        {
            var manager = new AuditingManager(new NullValueOptions(), new ProbeAmbientProvider(),
                Array.Empty<IAuditContributor>(), new NoopAuditStore(), new EmptyServiceProvider(),
                NullLogger<AuditingManager>.Instance);

            using var scope = manager.BeginScope();

            scope.Info.ApplicationName.ShouldNotBeNullOrWhiteSpace();
            scope.Info.Id.ShouldNotBe(Guid.Empty);
        }

        [Fact]
        public async Task Scope_DropsAllActions_WhenTheLimitIsZero()
        {
            var manager = CreateManager(new ProbeAmbientProvider(), NullLogger<AuditingManager>.Instance,
                new AuditingOptions { ApplicationName = "Coverage", IsEnabled = true, MaxActionsPerScope = 0 });
            using (var scope = manager.BeginScope())
            {
                scope.AddAction(new AuditActionInfo { TypeName = "Target", MethodName = "One" });

                scope.Info.Actions.ShouldBeEmpty();
                scope.Info.DroppedActions.ShouldBe(1);
                (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Skipped);
            }
        }

        [Fact]
        public void Collector_HandlesNullArgumentsAndASerializerThatIsUnavailable()
        {
            var method = Method<ParameterTarget>(nameof(ParameterTarget.Accept));
            var options = new AuditingOptions { CaptureParameters = true, MaxParameterLength = 4096 };

            AuditParameterCollector.Capture(method, null, options, new RecordingSerializer(), NullLogger.Instance)
                .ShouldBe("{}");
            AuditParameterCollector.Capture(method, new object[] { new CoverageSample { Name = "value" } },
                options, null, NullLogger.Instance).ShouldBe(AuditParameterCollector.UnserializableJson);
        }

        [Fact]
        public void Sanitizer_HandlesValueTypeContainersWithoutReferenceTracking()
        {
            var result = AuditValueSanitizer.Sanitize(new CoverageStruct { Value = "boxed" },
                new AuditingOptions(), 0, new HashSet<object>(AuditReferenceEqualityComparer.Instance));

            var values = result.ShouldBeOfType<Dictionary<string, object>>();
            values["Value"].ShouldBe("boxed");
        }

        [Fact]
        public void JsonSerializer_SerializesNull()
        {
            new JsonAuditSerializer().Serialize(null).ShouldBe("null");
        }

        [Fact]
        public void Resolver_PrivateNullGuards_AreSafe()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var resolver = typeof(AuditedAttributeResolver);
            var method = Method<CoverageAuditedTarget>(nameof(CoverageAuditedTarget.Work));
            var explicitRule = resolver.GetMethod("GetMethodExplicitRule", flags);
            var interfaceRule = resolver.GetMethod("GetInterfaceMethodRule", flags);
            var sameMethod = resolver.GetMethod("AreSameMethod", flags);

            explicitRule.Invoke(null, new object[] { null }).ShouldBeNull();
            interfaceRule.Invoke(null, new object[] { null, method }).ShouldBeNull();
            interfaceRule.Invoke(null, new object[] { typeof(CoveragePlainTarget), null }).ShouldBeNull();
            sameMethod.Invoke(null, new object[] { null, null }).ShouldBe(true);
            sameMethod.Invoke(null, new object[] { method, null }).ShouldBe(false);
            sameMethod.Invoke(null, new object[] { null, method }).ShouldBe(false);
        }

        private static void RejectsNull(Action action)
        {
            var exception = Should.Throw<ArgumentNullException>(action);
            exception.ParamName.ShouldNotBeNullOrWhiteSpace();
        }

        private static MethodInfo Method<T>(string name)
        {
            return typeof(T).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        }

        private static AuditingManager CreateManager(
            IAmbientScopeProvider<IAuditScope> provider,
            ILogger<AuditingManager> logger,
            AuditingOptions options = null)
        {
            return new AuditingManager(
                Microsoft.Extensions.Options.Options.Create(options ?? new AuditingOptions { ApplicationName = "Coverage", IsEnabled = true }),
                provider,
                Array.Empty<IAuditContributor>(),
                new NoopAuditStore(),
                new EmptyServiceProvider(),
                logger);
        }

        private sealed class NullValueOptions : IOptions<AuditingOptions>
        {
            public AuditingOptions Value => null;
        }

        private struct CoverageStruct
        {
            public string Value { get; set; }
        }

        private sealed class RecordingLogger<T> : ILogger<T>
        {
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
                Entries.Add((logLevel, formatter(state, exception)));
            }
        }

        private sealed class RecordingSerializer : IAuditSerializer
        {
            public object Last { get; private set; }

            public string Serialize(object value)
            {
                Last = value;
                return "{}";
            }
        }

        private sealed class NoopAuditStore : IAuditingStore
        {
            public Task SaveAsync(AuditInfo info, CancellationToken cancellationToken = default)
            {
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

        private sealed class ProbeAmbientProvider : IAmbientScopeProvider<IAuditScope>
        {
            public IAuditScope Current { get; set; }

            public Func<IDisposable> HandleFactory { get; set; } = () => new NoopDisposable();

            public IAuditScope GetValue(string contextKey)
            {
                return Current;
            }

            public IDisposable BeginScope(string contextKey, IAuditScope value)
            {
                Current = value;
                return HandleFactory();
            }
        }

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }

        private sealed class ThrowingDisposable : IDisposable
        {
            public void Dispose()
            {
                throw new InvalidOperationException("ambient release failed");
            }
        }

        private sealed class RejectingScope : IAuditScope
        {
            public AuditInfo Info { get; } = new AuditInfo();

            public void AddAction(AuditActionInfo action)
            {
                throw new InvalidOperationException("scope rejected the action");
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

        private sealed class ProbeInvocation : IMethodInvocation
        {
            public ProbeInvocation(object target, MethodInfo method)
            {
                TargetObject = target;
                Method = method;
            }

            public object[] Arguments => Array.Empty<object>();

            public IReadOnlyDictionary<string, object> ArgumentsDictionary => new Dictionary<string, object>();

            public Type[] GenericArguments => Type.EmptyTypes;

            public object TargetObject { get; }

            public MethodInfo Method { get; }

            public object ReturnValue { get; set; }

            public int ProceedCount { get; private set; }

            public Task ProceedAsync()
            {
                ProceedCount++;
                return Task.CompletedTask;
            }
        }

        private sealed class TestConfigureServicesContext : ConfigureServicesContext
        {
            public TestConfigureServicesContext(IServiceCollection services, IConfiguration configuration)
                : base(null, services, configuration)
            {
            }
        }

        private sealed class RecordingProxyConventionalAction : IProxyConventionalAction
        {
            public Func<Type, bool> TypePredicate { get; private set; }

            public void Action(IProxyConventionalActionContext context)
            {
                TypePredicate = context.TypePredicate?.Compile();
            }
        }

        private sealed class ThrowingEnumerable : IEnumerable
        {
            public IEnumerator GetEnumerator()
            {
                throw new InvalidOperationException("enumeration failed");
            }
        }

        private sealed class CoverageSample
        {
            public string Name { get; set; }
        }

        private sealed class ParameterTarget
        {
            public void Accept(object value)
            {
            }
        }

        [Audited]
        private class CoverageAuditedTarget
        {
            public virtual void Work()
            {
            }
        }

        private class CoveragePlainTarget
        {
            public void Work()
            {
            }
        }

        private interface ICoverageUnrelated
        {
            void Other();
        }

        private interface ICoverageUnused
        {
            void Missing();
        }

        private sealed class CoveragePlainWithInterface : ICoverageUnrelated
        {
            public void Other()
            {
            }
        }
    }
}
