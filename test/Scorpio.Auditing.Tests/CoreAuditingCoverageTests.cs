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

        private static MethodInfo Method<T>(string name)
        {
            return typeof(T).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        }

        private static AuditingManager CreateManager(
            IAmbientScopeProvider<IAuditScope> provider,
            ILogger<AuditingManager> logger)
        {
            return new AuditingManager(
                Microsoft.Extensions.Options.Options.Create(new AuditingOptions { ApplicationName = "Coverage", IsEnabled = true }),
                provider,
                Array.Empty<IAuditContributor>(),
                new NoopAuditStore(),
                new EmptyServiceProvider(),
                logger);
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
