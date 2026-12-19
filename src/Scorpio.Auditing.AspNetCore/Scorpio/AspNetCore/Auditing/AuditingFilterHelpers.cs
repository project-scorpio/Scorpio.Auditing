using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Scorpio.Aspects;
using Scorpio.Auditing;
using Scorpio.DynamicProxy;

namespace Scorpio.AspNetCore.Auditing
{
    internal static class AuditingFilterHelpers
    {
        internal static object Unwrap(object target)
        {
            if (target == null)
            {
                return null;
            }

            try
            {
                return target.UnProxy() ?? target;
            }
            catch
            {
                return target;
            }
        }

        internal static AuditActionInfo CreateAction(
            object target,
            MethodInfo method,
            IDictionary<string, object> arguments,
            AuditingOptions options,
            IAuditSerializer serializer,
            ILogger logger)
        {
            var type = target.GetType();
            var action = new AuditActionInfo
            {
                TypeName = type.FullName ?? type.Name,
                MethodName = method.Name,
                StartedAt = DateTimeOffset.UtcNow,
            };

            if (options.CaptureParameters)
            {
                try
                {
                    var parameters = method.GetParameters();
                    var values = new object[parameters.Length];
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        if (arguments != null && arguments.TryGetValue(parameters[i].Name, out var value))
                        {
                            values[i] = value;
                        }
                    }

                    action.Parameters = AuditParameterCollector.Capture(method, values, options, serializer, logger);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to prepare MVC audit parameters for method {MethodName}; using a placeholder.", method.Name);
                    action.Parameters = AuditParameterCollector.UnserializableJson;
                }
            }

            return action;
        }

        internal static void SafeAddAction(IAuditScope scope, AuditActionInfo action, ILogger logger)
        {
            try
            {
                scope.AddAction(action);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to record MVC auditing action {TypeName}.{MethodName}.", action.TypeName, action.MethodName);
            }
        }

        internal static void SafeAddException(IAuditScope scope, Exception exception, ILogger logger)
        {
            try
            {
                scope.AddException(exception);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to record a handled MVC exception for auditing.");
            }
        }
    }
}
