using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Scorpio.Auditing;
using Scorpio.AspNetCore.Auditing;

using Shouldly;

using Xunit;

namespace Scorpio.Auditing.AspNetCore.Tests
{
    public class AdditionalCoverageTests
    {
        [Fact]
        public void RegistrationExtensions_RejectNullServices()
        {
            Should.Throw<ArgumentNullException>(() => ScorpioAuditingServiceCollectionExtensions.AddScorpioAuditing(null));
            Should.Throw<ArgumentNullException>(() => ScorpioAuditingServiceCollectionExtensions.AddAuditingMvc(null));
            Should.Throw<ArgumentNullException>(() => ScorpioAuditingServiceCollectionExtensions.AddAuditingRazorPages(null));
        }

        [Fact]
        public void UseScorpioAuditing_RejectsANullApplication()
        {
            Should.Throw<ArgumentNullException>(() =>
                ScorpioAuditingApplicationBuilderExtensions.UseScorpioAuditing(null));
        }

        [Fact]
        public async Task RazorPagesRegistration_AddsThePageFilter_AndSelectionIsANoop()
        {
            var services = new ServiceCollection();
            services.AddScorpioAuditing();
            services.AddAuditingRazorPages();
            using var provider = services.BuildServiceProvider();
            var options = new MvcOptions();

            foreach (var configurator in provider.GetServices<IConfigureOptions<MvcOptions>>())
            {
                configurator.Configure(options);
            }

            options.Filters.ShouldHaveSingleItem().ShouldBeOfType<ServiceFilterAttribute>()
                .ServiceType.ShouldBe(typeof(AuditingPageFilter));

            var filter = provider.GetRequiredService<AuditingPageFilter>();
            await Should.NotThrowAsync(() => filter.OnPageHandlerSelectionAsync(null));
        }

        [Fact]
        public void FilterHelpers_UnwrapNull_AndHandleParameterPreparationFailure()
        {
            AuditingFilterHelpers.Unwrap(null).ShouldBeNull();
            var logger = new RecordingLogger<FilterCoverageTarget>();
            var action = AuditingFilterHelpers.CreateAction(
                new FilterCoverageTarget(),
                typeof(FilterCoverageTarget).GetMethod(nameof(FilterCoverageTarget.Save)),
                new ThrowingArgumentDictionary(),
                new AuditingOptions { CaptureParameters = true },
                new JsonAuditSerializer(),
                logger);

            action.Parameters.ShouldBe(AuditParameterCollector.UnserializableJson);
            logger.Entries.ShouldContain(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("Failed to prepare MVC audit parameters"));
        }

        [Fact]
        public void FilterHelpers_LogAndSwallowScopeFailures()
        {
            var logger = new RecordingLogger<FilterCoverageTarget>();
            var scope = new RejectingAuditScope();

            Should.NotThrow(() => AuditingFilterHelpers.SafeAddAction(scope,
                new AuditActionInfo { TypeName = "Target", MethodName = "Action" }, logger));
            Should.NotThrow(() => AuditingFilterHelpers.SafeAddException(scope,
                new InvalidOperationException("handled"), logger));

            logger.Entries.ShouldContain(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("Failed to record MVC auditing action"));
            logger.Entries.ShouldContain(entry =>
                entry.Level == LogLevel.Warning && entry.Message.Contains("Failed to record a handled MVC exception"));
        }

        [Fact]
        public void Components_RejectNullDependencies()
        {
            using var provider = new ServiceCollection()
                .AddScorpioAuditing()
                .BuildServiceProvider();
            var manager = provider.GetRequiredService<IAuditingManager>();
            var options = Microsoft.Extensions.Options.Options.Create(new AuditingOptions());
            var serializer = new JsonAuditSerializer();
            var actionLogger = NullLogger<AuditingActionFilter>.Instance;
            var pageLogger = NullLogger<AuditingPageFilter>.Instance;
            var middlewareLogger = NullLogger<AuditingMiddleware>.Instance;
            RequestDelegate next = _ => Task.CompletedTask;

            Should.Throw<ArgumentNullException>(() => new AuditingActionFilter(null, options, serializer, actionLogger));
            Should.Throw<ArgumentNullException>(() => new AuditingActionFilter(manager, null, serializer, actionLogger));
            Should.Throw<ArgumentNullException>(() => new AuditingActionFilter(manager, options, null, actionLogger));
            Should.Throw<ArgumentNullException>(() => new AuditingActionFilter(manager, options, serializer, null));

            Should.Throw<ArgumentNullException>(() => new AuditingPageFilter(null, options, serializer, pageLogger));
            Should.Throw<ArgumentNullException>(() => new AuditingPageFilter(manager, null, serializer, pageLogger));
            Should.Throw<ArgumentNullException>(() => new AuditingPageFilter(manager, options, null, pageLogger));
            Should.Throw<ArgumentNullException>(() => new AuditingPageFilter(manager, options, serializer, null));

            Should.Throw<ArgumentNullException>(() => new AuditingMiddleware(null, middlewareLogger));
            Should.Throw<ArgumentNullException>(() => new AuditingMiddleware(next, null));
            Should.Throw<ArgumentNullException>(() => new HttpContextCurrentPrincipalAccessor(null));
        }

        [Fact]
        public void FilterHelpers_UsesMissingArgumentsAsNull_WhenCapturingParameters()
        {
            var action = AuditingFilterHelpers.CreateAction(
                new FilterCoverageTarget(),
                typeof(FilterCoverageTarget).GetMethod(nameof(FilterCoverageTarget.Save)),
                new Dictionary<string, object>(),
                new AuditingOptions { CaptureParameters = true },
                new JsonAuditSerializer(),
                NullLogger.Instance);

            action.Parameters.ShouldBe("{\"value\":null}");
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

        private sealed class ThrowingArgumentDictionary : Dictionary<string, object>, IDictionary<string, object>
        {
            bool IDictionary<string, object>.TryGetValue(string key, out object value)
            {
                throw new InvalidOperationException("argument lookup failed");
            }
        }

        private sealed class RejectingAuditScope : IAuditScope
        {
            public AuditInfo Info { get; } = new AuditInfo();

            public void AddAction(AuditActionInfo action)
            {
                throw new InvalidOperationException("scope rejected action");
            }

            public void AddException(Exception exception)
            {
                throw new InvalidOperationException("scope rejected exception");
            }

            public Task<AuditSaveResult> SaveAsync(CancellationToken cancellationToken = default)
            {
                return Task.FromResult(AuditSaveResult.Saved);
            }

            public void Dispose()
            {
            }
        }

        private sealed class FilterCoverageTarget
        {
            public void Save(string value)
            {
            }
        }
    }
}
