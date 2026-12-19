using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Scorpio.Auditing;
using Scorpio.AspNetCore.Auditing;
using Scorpio.DynamicProxy;

using Shouldly;

using Xunit;

namespace Scorpio.Auditing.AspNetCore.Tests
{
    public class AspNetCoreAuditingTests
    {
        [Fact]
        public async Task AuthenticatedMvcAction_IsSavedOnce_WithUserAndRedactedParameters()
        {
            await using var app = await AuditWebApp.StartAsync();
            app.Client.DefaultRequestHeaders.Add("X-Test-User", "Alice");
            var response = await app.Client.GetAsync("/audit/hello?name=Alice&password=topsecret");
            response.IsSuccessStatusCode.ShouldBeTrue();
            (await response.Content.ReadAsStringAsync()).ShouldBe("ok:Alice");

            var saved = app.Store.Saved.ShouldHaveSingleItem();
            saved.ApplicationName.ShouldBe("WebApp");
            saved.UserId.ShouldBe("user-7");
            saved.UserName.ShouldBe("Alice");
            var action = saved.Actions.ShouldHaveSingleItem();
            action.MethodName.ShouldBe(nameof(AuditTestController.Hello));
            action.Parameters.ShouldNotBeNull();
            action.Parameters.ShouldNotContain("topsecret");
            action.Parameters.ShouldContain("[REDACTED]");
            saved.Exceptions.ShouldBeEmpty();
        }

        [Fact]
        public async Task AnonymousRequest_IsNotAuditedByDefault_ButIsWhenOptedIn()
        {
            await using (var app = await AuditWebApp.StartAsync())
            {
                var response = await app.Client.GetAsync("/audit/hello?name=Bob&password=x");
                response.IsSuccessStatusCode.ShouldBeTrue();
                app.Store.Attempts.ShouldBe(0);
            }

            await using (var app = await AuditWebApp.StartAsync(options => options.IsEnabledForAnonymousUsers = true))
            {
                var response = await app.Client.GetAsync("/audit/hello?name=Bob&password=x");
                response.IsSuccessStatusCode.ShouldBeTrue();
                var saved = app.Store.Saved.ShouldHaveSingleItem();
                saved.UserId.ShouldBeNull();
                saved.UserName.ShouldBeNull();
                saved.Actions.ShouldHaveSingleItem();
            }
        }

        [Fact]
        public async Task DisabledAuditing_CreatesNoScopeAndNoRecord()
        {
            await using var app = await AuditWebApp.StartAsync(options => options.IsEnabled = false);
            app.Client.DefaultRequestHeaders.Add("X-Test-User", "Alice");
            var response = await app.Client.GetAsync("/audit/hello?name=Alice&password=x");
            response.IsSuccessStatusCode.ShouldBeTrue();
            app.Store.Attempts.ShouldBe(0);
        }

        [Fact]
        public async Task UnhandledException_IsCapturedOnce_AndOriginalResponseIsPreserved()
        {
            await using var app = await AuditWebApp.StartAsync();
            app.Client.DefaultRequestHeaders.Add("X-Test-User", "Alice");
            var response = await app.Client.GetAsync("/audit/fail");
            ((int)response.StatusCode).ShouldBe(500);
            (await response.Content.ReadAsStringAsync()).ShouldBe("handled");

            var saved = app.Store.Saved.ShouldHaveSingleItem();
            saved.Actions.ShouldHaveSingleItem();
            var exception = saved.Exceptions.ShouldHaveSingleItem();
            exception.TypeName.ShouldBe(typeof(InvalidOperationException).FullName);
            exception.Message.ShouldBe("boom");
        }

        [Fact]
        public async Task StoreFailure_DoesNotBreakResponse_OrMaskStackTrace()
        {
            await using var app = await AuditWebApp.StartAsync(throwStore: true);
            app.Client.DefaultRequestHeaders.Add("X-Test-User", "Alice");
            var response = await app.Client.GetAsync("/audit/hello?name=Alice&password=x");
            response.IsSuccessStatusCode.ShouldBeTrue();
            app.Store.Attempts.ShouldBe(1);
            app.Store.Saved.ShouldBeEmpty();
        }

        [Fact]
        public async Task StoreFailure_OnException_StillPreservesHandledErrorResponse()
        {
            await using var app = await AuditWebApp.StartAsync(throwStore: true);
            app.Client.DefaultRequestHeaders.Add("X-Test-User", "Alice");
            var response = await app.Client.GetAsync("/audit/fail");
            ((int)response.StatusCode).ShouldBe(500);
            (await response.Content.ReadAsStringAsync()).ShouldBe("handled");
            app.Store.Attempts.ShouldBe(1);
        }

        [Fact]
        public async Task MvcFilter_SuppressesInterceptorForSameController_ButNotForNestedService()
        {
            await using var app = await AuditWebApp.StartAsync();
            app.Client.DefaultRequestHeaders.Add("X-Test-User", "Alice");
            (await (await app.Client.GetAsync("/audit/duplicate")).Content.ReadAsStringAsync()).ShouldBe("ok");
            app.Store.Saved.Single().Actions.Count.ShouldBe(1);
            app.Store.Saved.Single().Actions[0].TypeName.ShouldBe(typeof(AuditTestController).FullName);

            var response = await app.Client.GetAsync("/audit/nested");
            response.IsSuccessStatusCode.ShouldBeTrue();
            var second = app.Store.Saved[1];
            second.Actions.Count.ShouldBe(2);
            second.Actions.Select(a => a.MethodName).ShouldContain(nameof(AuditTestController.Nested));
            second.Actions.Select(a => a.MethodName).ShouldContain(nameof(NestedAuditedService.Work));
        }

        [Fact]
        public async Task RequestAborted_DoesNotCancelAuditSave()
        {
            var store = new RecordingAuditStore();
            var services = new ServiceCollection();
            services.AddSingleton<IAuditingStore>(store);
            services.AddScorpioAuditing(options =>
            {
                options.ApplicationName = "AbortApp";
                options.AuditSaveTimeout = TimeSpan.FromSeconds(2);
            });
            await using var provider = services.BuildServiceProvider();
            using var serviceScope = provider.CreateScope();
            var manager = serviceScope.ServiceProvider.GetRequiredService<IAuditingManager>();
            var options = serviceScope.ServiceProvider.GetRequiredService<IOptions<AuditingOptions>>();
            var accessor = serviceScope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            using var aborted = new CancellationTokenSource();
            aborted.Cancel();
            var context = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "u1") }, "test")),
                RequestAborted = aborted.Token,
            };
            accessor.HttpContext = context;
            var middleware = new AuditingMiddleware(async _ =>
            {
                manager.Current.ShouldNotBeNull();
                manager.Current.AddAction(new AuditActionInfo { TypeName = "Endpoint", MethodName = "Run" });
                await Task.CompletedTask;
            }, NullLogger<AuditingMiddleware>.Instance);

            await middleware.InvokeAsync(context, manager, options);
            store.Saved.ShouldHaveSingleItem().UserId.ShouldBe("u1");
            manager.Current.ShouldBeNull();
        }

        [Fact]
        public async Task PageFilter_RecordsAuditedHandler_AndSkipsUnmarkedHandler()
        {
            var store = new RecordingAuditStore();
            var services = new ServiceCollection();
            services.AddSingleton<IAuditingStore>(store);
            services.AddScorpioAuditing(options => options.ApplicationName = "PagesApp");
            services.AddOptions();
            await using var provider = services.BuildServiceProvider();
            using var serviceScope = provider.CreateScope();
            var manager = serviceScope.ServiceProvider.GetRequiredService<IAuditingManager>();
            var filter = serviceScope.ServiceProvider.GetRequiredService<AuditingPageFilter>();
            var page = new FakePageModel();

            using (var scope = manager.BeginScope())
            {
                await InvokePageFilter(filter, page, nameof(FakePageModel.OnGetAudited));
                scope.Info.Actions.ShouldHaveSingleItem().MethodName.ShouldBe(nameof(FakePageModel.OnGetAudited));
                (await scope.SaveAsync()).ShouldBe(AuditSaveResult.Saved);
            }

            using (var scope = manager.BeginScope())
            {
                await InvokePageFilter(filter, page, nameof(FakePageModel.OnGetUnmarked));
                scope.Info.Actions.ShouldBeEmpty();
            }

            store.Saved.ShouldHaveSingleItem().Actions.ShouldHaveSingleItem();
        }

        private static async Task InvokePageFilter(AuditingPageFilter filter, FakePageModel page, string methodName)
        {
            var httpContext = new DefaultHttpContext();
            var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor());
            var pageContext = new PageContext(actionContext);
            var filters = new List<IFilterMetadata>();
            var descriptor = new HandlerMethodDescriptor { MethodInfo = typeof(FakePageModel).GetMethod(methodName) };
            var arguments = new Dictionary<string, object>();
            var executing = new PageHandlerExecutingContext(pageContext, filters, descriptor, arguments, page);
            await filter.OnPageHandlerExecutionAsync(executing, () => Task.FromResult(
                new PageHandlerExecutedContext(pageContext, filters, descriptor, page)));
        }
    }

    internal sealed class AuditWebApp : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private AuditWebApp(WebApplication app, HttpClient client, RecordingAuditStore store)
        {
            _app = app;
            Client = client;
            Store = store;
        }

        internal HttpClient Client { get; }

        internal RecordingAuditStore Store { get; }

        internal static async Task<AuditWebApp> StartAsync(Action<AuditingOptions> configure = null, bool throwStore = false)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Production,
                ApplicationName = "Scorpio.Auditing.AspNetCore.Tests",
                ContentRootPath = AppContext.BaseDirectory,
            });
            builder.WebHost.UseTestServer();
            var store = new RecordingAuditStore { Throw = throwStore };
            builder.Services.AddSingleton<IAuditingStore>(store);
            builder.Services.AddControllers().AddApplicationPart(typeof(AuditWebApp).Assembly);
            builder.Services.AddScorpioAuditing(options =>
            {
                options.ApplicationName = "WebApp";
                options.CaptureParameters = true;
                configure?.Invoke(options);
            });
            builder.Services.AddAuditingMvc();
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                catch
                {
                    if (!context.Response.HasStarted)
                    {
                        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                        await context.Response.WriteAsync("handled");
                    }
                }
            });
            app.UseRouting();
            app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-User", out var names) && names.Count > 0)
                {
                    context.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, "user-7"),
                        new Claim("sub", "other"),
                        new Claim(ClaimTypes.Name, names[0]),
                    }, "Test"));
                }

                await next();
            });
            app.UseScorpioAuditing();
            app.MapControllers();
            await app.StartAsync();
            return new AuditWebApp(app, app.GetTestClient(), store);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    internal sealed class RecordingAuditStore : IAuditingStore
    {
        internal bool Throw { get; set; }

        internal int Attempts { get; private set; }

        internal List<AuditInfo> Saved { get; } = new List<AuditInfo>();

        public Task SaveAsync(AuditInfo info, CancellationToken cancellationToken = default)
        {
            Attempts++;
            if (Throw)
            {
                throw new InvalidOperationException("store unavailable");
            }

            Saved.Add(info);
            return Task.CompletedTask;
        }
    }

    [Route("audit")]
    public sealed class AuditTestController : ControllerBase
    {
        private readonly AuditingInterceptor _interceptor;

        public AuditTestController(AuditingInterceptor interceptor)
        {
            _interceptor = interceptor;
        }

        [Audited]
        [HttpGet("hello")]
        public string Hello([FromQuery] string name, [FromQuery] string password)
        {
            return "ok:" + name;
        }

        [Audited]
        [HttpGet("fail")]
        public string Fail()
        {
            throw new InvalidOperationException("boom");
        }

        [Audited]
        [HttpGet("duplicate")]
        public async Task<string> Duplicate()
        {
            var method = typeof(AuditTestController).GetMethod(nameof(Duplicate));
            await _interceptor.InterceptAsync(new TestInvocation(this, method));
            return "ok";
        }

        [Audited]
        [HttpGet("nested")]
        public async Task<string> Nested()
        {
            await _interceptor.InterceptAsync(new TestInvocation(new NestedAuditedService(), typeof(NestedAuditedService).GetMethod(nameof(NestedAuditedService.Work))));
            return "ok";
        }
    }

    [Audited]
    internal sealed class NestedAuditedService
    {
        public void Work()
        {
        }
    }

    internal sealed class FakePageModel
    {
        [Audited]
        public void OnGetAudited()
        {
        }

        public void OnGetUnmarked()
        {
        }
    }

    internal sealed class TestInvocation : IMethodInvocation
    {
        public TestInvocation(object target, MethodInfo method)
        {
            TargetObject = target;
            Method = method;
            Arguments = Array.Empty<object>();
            ArgumentsDictionary = new Dictionary<string, object>();
        }

        public object[] Arguments { get; }

        public IReadOnlyDictionary<string, object> ArgumentsDictionary { get; }

        public Type[] GenericArguments { get; } = Array.Empty<Type>();

        public object TargetObject { get; }

        public MethodInfo Method { get; }

        public object ReturnValue { get; set; }

        public Task ProceedAsync()
        {
            return Task.CompletedTask;
        }
    }
}
