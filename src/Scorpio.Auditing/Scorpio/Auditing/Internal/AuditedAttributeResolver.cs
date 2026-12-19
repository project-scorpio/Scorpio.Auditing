using System;
using System.Collections.Generic;
using System.Reflection;

namespace Scorpio.Auditing
{
    internal static class AuditedAttributeResolver
    {
        private const BindingFlags _instanceMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        /// <summary>
        /// Enumerates the precedence rules from the most specific declaration to the least specific one:
        /// implementation method, mapped interface methods, implementation type, implemented interfaces.
        /// </summary>
        internal static bool ShouldAudit(Type targetType, MethodInfo invokedMethod)
        {
            if (targetType == null || invokedMethod == null)
            {
                return false;
            }

            var implementationMethod = ResolveImplementationMethod(targetType, invokedMethod) ?? invokedMethod;

            var implementationRule = GetMethodExplicitRule(implementationMethod);
            if (implementationRule.HasValue)
            {
                return implementationRule.Value;
            }

            var interfaceMethodRule = GetInterfaceMethodRule(targetType, implementationMethod);
            if (interfaceMethodRule.HasValue)
            {
                return interfaceMethodRule.Value;
            }

            var typeRule = GetTypeRule(targetType);
            if (typeRule.HasValue)
            {
                return typeRule.Value;
            }

            return GetInterfaceTypeRule(targetType) ?? false;
        }

        internal static bool MightAudit(Type type)
        {
            if (type == null || type.IsInterface || type.IsValueType || type.IsEnum)
            {
                return false;
            }

            if (GetTypeRule(type) == true || GetInterfaceTypeRule(type) == true)
            {
                return true;
            }

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (GetMethodExplicitRule(method) == true || GetInterfaceMethodRule(type, method) == true)
                {
                    return true;
                }
            }

            return false;
        }

        internal static MethodInfo ResolveImplementationMethod(Type targetType, MethodInfo invokedMethod)
        {
            if (targetType == null || invokedMethod == null)
            {
                return invokedMethod;
            }

            if (invokedMethod.DeclaringType != null && invokedMethod.DeclaringType.IsInterface)
            {
                foreach (var implementedInterface in targetType.GetInterfaces())
                {
                    InterfaceMapping mapping;
                    try
                    {
                        mapping = targetType.GetInterfaceMap(implementedInterface);
                    }
                    catch
                    {
                        continue;
                    }

                    for (var i = 0; i < mapping.InterfaceMethods.Length; i++)
                    {
                        if (AreSameMethod(mapping.InterfaceMethods[i], invokedMethod))
                        {
                            return mapping.TargetMethods[i];
                        }
                    }
                }

                return invokedMethod;
            }

            var root = invokedMethod.GetBaseDefinition();
            for (var type = targetType; type != null; type = type.BaseType)
            {
                foreach (var candidate in type.GetMethods(_instanceMethods | BindingFlags.DeclaredOnly))
                {
                    if (AreSameMethod(candidate.GetBaseDefinition(), root))
                    {
                        return candidate;
                    }
                }
            }

            return invokedMethod;
        }

        private static bool? GetMethodExplicitRule(MethodInfo method)
        {
            if (method == null)
            {
                return null;
            }

            var root = method.GetBaseDefinition();
            for (var type = method.DeclaringType; type != null; type = type.BaseType)
            {
                foreach (var candidate in type.GetMethods(_instanceMethods | BindingFlags.DeclaredOnly))
                {
                    if (!AreSameMethod(candidate.GetBaseDefinition(), root))
                    {
                        continue;
                    }

                    var disable = candidate.IsDefined(typeof(DisableAuditingAttribute), false);
                    var audited = candidate.IsDefined(typeof(AuditedAttribute), false);
                    if (disable)
                    {
                        return false;
                    }

                    if (audited)
                    {
                        return true;
                    }
                }
            }

            return null;
        }

        private static bool? GetInterfaceMethodRule(Type targetType, MethodInfo implementationMethod)
        {
            if (targetType == null || implementationMethod == null || implementationMethod.DeclaringType == null || implementationMethod.DeclaringType.IsInterface)
            {
                return null;
            }

            bool? enabled = null;
            foreach (var implementedInterface in targetType.GetInterfaces())
            {
                InterfaceMapping mapping;
                try
                {
                    mapping = targetType.GetInterfaceMap(implementedInterface);
                }
                catch
                {
                    continue;
                }

                for (var i = 0; i < mapping.TargetMethods.Length; i++)
                {
                    var targetMethod = mapping.TargetMethods[i];
                    if (targetMethod == null || !AreSameMethod(targetMethod, implementationMethod))
                    {
                        continue;
                    }

                    var interfaceMethod = mapping.InterfaceMethods[i];
                    if (interfaceMethod.IsDefined(typeof(DisableAuditingAttribute), false))
                    {
                        return false;
                    }

                    if (interfaceMethod.IsDefined(typeof(AuditedAttribute), false))
                    {
                        enabled = true;
                    }
                }
            }

            return enabled;
        }

        private static bool? GetTypeRule(Type targetType)
        {
            for (var type = targetType; type != null && type != typeof(object); type = type.BaseType)
            {
                if (type.IsDefined(typeof(DisableAuditingAttribute), false))
                {
                    return false;
                }

                if (type.IsDefined(typeof(AuditedAttribute), false) || typeof(IAuditingEnabled).IsAssignableFrom(type))
                {
                    return true;
                }
            }

            return null;
        }

        private static bool? GetInterfaceTypeRule(Type targetType)
        {
            bool? enabled = null;
            var interfaces = targetType.GetInterfaces();
            if (interfaces.Length == 0)
            {
                return null;
            }

            foreach (var implementedInterface in interfaces)
            {
                var rule = GetSingleInterfaceTypeRule(implementedInterface, new HashSet<Type>());
                if (rule == false)
                {
                    return false;
                }

                if (rule == true)
                {
                    enabled = true;
                }
            }

            return enabled;
        }

        private static bool? GetSingleInterfaceTypeRule(Type interfaceType, HashSet<Type> visited)
        {
            if (!visited.Add(interfaceType))
            {
                return null;
            }

            if (interfaceType.IsDefined(typeof(DisableAuditingAttribute), false))
            {
                return false;
            }

            if (interfaceType.IsDefined(typeof(AuditedAttribute), false) || typeof(IAuditingEnabled).IsAssignableFrom(interfaceType))
            {
                return true;
            }

            bool? enabled = null;
            foreach (var inheritedInterface in interfaceType.GetInterfaces())
            {
                var rule = GetSingleInterfaceTypeRule(inheritedInterface, visited);
                if (rule == false)
                {
                    return false;
                }

                if (rule == true)
                {
                    enabled = true;
                }
            }

            return enabled;
        }

        private static bool AreSameMethod(MethodInfo left, MethodInfo right)
        {
            if (ReferenceEquals(left, right) || left == right)
            {
                return true;
            }

            if (left == null || right == null)
            {
                return false;
            }

            try
            {
                return left.MetadataToken == right.MetadataToken && left.Module == right.Module;
            }
            catch
            {
                return left.Name == right.Name
                    && left.DeclaringType == right.DeclaringType
                    && left.GetParameters().Length == right.GetParameters().Length;
            }
        }
    }
}
