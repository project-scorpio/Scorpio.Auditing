using System;
using System.Reflection;

using Microsoft.Extensions.Logging;

namespace Scorpio.Auditing
{
    internal static class AuditParameterCollector
    {
        internal const string RedactedPlaceholder = "[REDACTED]";
        internal const string IgnoredPlaceholder = "[IGNORED]";
        internal const string UnserializablePlaceholder = "[UNSERIALIZABLE]";
        internal const string TruncatedPlaceholder = "[TRUNCATED]";

        // Top-level placeholder values are valid JSON strings when stored as the whole Parameters field.
        internal const string UnserializableJson = "\"[UNSERIALIZABLE]\"";
        internal const string TruncatedJson = "\"[TRUNCATED]\"";

        internal static string Capture(MethodInfo method, object[] arguments, AuditingOptions options, IAuditSerializer serializer, ILogger logger)
        {
            if (method == null)
            {
                return UnserializableJson;
            }

            try
            {
                var parameters = method.GetParameters();
                var values = arguments ?? Array.Empty<object>();
                var snapshot = new System.Collections.Generic.Dictionary<string, object>(StringComparer.Ordinal);

                for (var i = 0; i < parameters.Length || i < values.Length; i++)
                {
                    string name;
                    if (i < parameters.Length)
                    {
                        name = string.IsNullOrEmpty(parameters[i].Name) ? "arg" + i : parameters[i].Name;
                    }
                    else
                    {
                        name = "arg" + i;
                    }

                    if (i < parameters.Length && IsSensitiveName(parameters[i].Name, options))
                    {
                        snapshot[name] = RedactedPlaceholder;
                        continue;
                    }

                    var value = i < values.Length ? values[i] : null;
                    try
                    {
                        var path = new System.Collections.Generic.HashSet<object>(AuditReferenceEqualityComparer.Instance);
                        snapshot[name] = AuditValueSanitizer.Sanitize(value, options, 0, path);
                    }
                    catch (Exception ex)
                    {
                        logger?.LogWarning(ex, "Failed to prepare audit parameter {ParameterName} for method {MethodName}; using a placeholder.", name, method.Name);
                        snapshot[name] = UnserializablePlaceholder;
                    }
                }

                var serialized = serializer?.Serialize(snapshot);
                if (string.IsNullOrEmpty(serialized))
                {
                    return UnserializableJson;
                }

                if (options.MaxParameterLength >= 0 && serialized.Length > options.MaxParameterLength)
                {
                    return TruncatedJson;
                }

                return serialized;
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to prepare audit parameters for method {MethodName}; using a placeholder.", method.Name);
                return UnserializableJson;
            }
        }

        internal static bool IsSensitiveName(string name, AuditingOptions options)
        {
            if (string.IsNullOrEmpty(name) || options?.IgnoredParameterNames == null)
            {
                return false;
            }

            foreach (var pattern in options.IgnoredParameterNames)
            {
                if (!string.IsNullOrEmpty(pattern) && name.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
