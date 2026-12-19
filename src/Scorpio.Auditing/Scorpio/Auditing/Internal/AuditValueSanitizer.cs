using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace Scorpio.Auditing
{
    internal static class AuditValueSanitizer
    {
        internal const int MaxDepth = 32;

        internal static object Sanitize(object value, AuditingOptions options, int depth, HashSet<object> path)
        {
            if (value == null)
            {
                return null;
            }

            var type = value.GetType();
            if (IsIgnored(type, value, options))
            {
                return AuditParameterCollector.IgnoredPlaceholder;
            }

            if (IsSimple(type))
            {
                return value;
            }

            if (depth >= MaxDepth)
            {
                return AuditParameterCollector.UnserializablePlaceholder;
            }

            var trackReference = !type.IsValueType;
            if (trackReference && !path.Add(value))
            {
                return AuditParameterCollector.UnserializablePlaceholder;
            }

            try
            {
                if (value is IDictionary dictionary)
                {
                    var result = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (DictionaryEntry entry in dictionary)
                    {
                        var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty;
                        result[key] = Sanitize(entry.Value, options, depth + 1, path);
                    }

                    return result;
                }

                if (value is IEnumerable enumerable)
                {
                    var result = new List<object>();
                    foreach (var item in enumerable)
                    {
                        result.Add(Sanitize(item, options, depth + 1, path));
                    }

                    return result;
                }

                var properties = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!property.CanRead || property.GetIndexParameters().Length != 0)
                    {
                        continue;
                    }

                    object propertyValue;
                    try
                    {
                        propertyValue = property.GetValue(value, null);
                    }
                    catch
                    {
                        properties[property.Name] = AuditParameterCollector.UnserializablePlaceholder;
                        continue;
                    }

                    if (propertyValue == null)
                    {
                        continue;
                    }

                    properties[property.Name] = Sanitize(propertyValue, options, depth + 1, path);
                }

                return properties;
            }
            finally
            {
                if (trackReference)
                {
                    path.Remove(value);
                }
            }
        }

        private static bool IsIgnored(Type type, object value, AuditingOptions options)
        {
            var ignoredTypes = options?.IgnoredTypes;
            if (ignoredTypes == null)
            {
                return false;
            }

            foreach (var ignoredType in ignoredTypes)
            {
                if (ignoredType == null)
                {
                    continue;
                }

                if (ignoredType.IsInstanceOfType(value))
                {
                    return true;
                }

                if (ignoredType.IsGenericTypeDefinition)
                {
                    for (var current = type; current != null; current = current.BaseType)
                    {
                        if (current.IsGenericType && current.GetGenericTypeDefinition() == ignoredType)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool IsSimple(Type type)
        {
            if (type.IsEnum)
            {
                return true;
            }

            return type == typeof(string)
                || type == typeof(char)
                || type == typeof(bool)
                || type == typeof(byte)
                || type == typeof(sbyte)
                || type == typeof(short)
                || type == typeof(ushort)
                || type == typeof(int)
                || type == typeof(uint)
                || type == typeof(long)
                || type == typeof(ulong)
                || type == typeof(float)
                || type == typeof(double)
                || type == typeof(decimal)
                || type == typeof(DateTime)
                || type == typeof(DateTimeOffset)
                || type == typeof(TimeSpan)
                || type == typeof(Guid)
                || type == typeof(Uri)
                || type == typeof(byte[]);
        }

    }

    internal sealed class AuditReferenceEqualityComparer : IEqualityComparer<object>
    {
        internal static readonly AuditReferenceEqualityComparer Instance = new AuditReferenceEqualityComparer();

        public new bool Equals(object x, object y)
        {
            return ReferenceEquals(x, y);
        }

        public int GetHashCode(object obj)
        {
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }
}
