using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using VarDump.CodeDom.CSharp;
using VarDump.CodeDom.VisualBasic;
using VarDump.Extensions;
using VarDump.Visitor.Descriptors;

namespace VarDump.Utils;

internal static class ReflectionUtils
{
    public static string ComposeCSharpVariableName(Type type)
    {
        var result = ComposeVariableName(type, GetFormattedCSharpTypeName);

        if (CSharpHelpers.IsKeyword(result) || string.Equals(type.Name, result, StringComparison.Ordinal))
        {
            result += "Value";
        }

        return result;
    }

    public static string ComposeVisualBasicVariableName(Type type)
    {
        var result = ComposeVariableName(type, GetFormattedVisualBasicTypeName);

        if (VisualBasicHelpers.IsKeyword(result) || string.Equals(type.Name, result, StringComparison.OrdinalIgnoreCase))
        {
            result += "Value";
        }

        return result;
    }

    private static string ComposeVariableName(Type type, Func<Type, string> typeNameFormatter)
    {
        var stringBuilder = new StringBuilder();

        stringBuilder.Append(typeNameFormatter(type).ToCamelCase());
        var innerType = GetCollectionItemType(type);

        while (innerType != type)
        {
            if (type == typeof(string) && innerType == typeof(char))
            {
                break;
            }
            stringBuilder.Append("Of");
            if (type.Name.Contains("Dictionary"))
            {
                var args = type.GetGenericArguments();
                innerType = args.Length > 0 ? args[args.Length - 1] : typeof(object);
            }
            stringBuilder.Append(typeNameFormatter(innerType).ToPascalCase());
            type = innerType;
            innerType = GetCollectionItemType(type);
        }

        return stringBuilder.ToString();
    }

    private static readonly Dictionary<string, string> VisualBasicReplacements = new(StringComparer.OrdinalIgnoreCase)
    {
        { "int16", "Short" },
        { "int32", "Integer" },
        { "int64", "Long" },
        { "uint16", "UShort" },
        { "uint32", "UInteger" },
        { "uint64", "ULong" },
        { "datetime", "Date" },
    };

    private static string GetFormattedVisualBasicTypeName(Type type)
    {
        var result = GetFormattedTypeName(type);

        return VisualBasicReplacements.TryGetValue(result, out string replacement)
            ? replacement
            : result;
    }

    private static readonly Dictionary<string, string> CSharpReplacements = new(StringComparer.OrdinalIgnoreCase)
    {
        { "int16", "short" },
        { "int32", "int" },
        { "int64", "long" },
        { "boolean", "bool" },
        { "uint16", "ushort" },
        { "uint32", "uint" },
        { "uint64", "ulong" },
        { "single", "float" }
    };

    private static string GetFormattedCSharpTypeName(Type type)
    {
        var result = GetFormattedTypeName(type);

        return CSharpReplacements.TryGetValue(result, out string replacement)
            ? replacement
            : result;
    }

    private static string GetFormattedTypeName(Type type)
    {
        var typeName = type.Name;

        var result = type.IsArray
            ? "array"
            : type.IsAnonymousType()
                ? "AnonymousType"
                : typeName.StartsWith("<")
                    ? typeName.Split(['<'], StringSplitOptions.RemoveEmptyEntries)[0].Split('>')[0]
                    : typeName.Split('`')[0];

        if (type.IsInterface && result.StartsWith("I", StringComparison.OrdinalIgnoreCase))
        {
            result = result.Substring(1);
        }
        return result;
    }

    private static Type GetCollectionItemType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }
        if (ImplementsGenericDefinition(type, typeof(IEnumerable<>), out Type genericListType))
        {
            if (genericListType.IsGenericTypeDefinition)
            {
                throw new Exception($"Type {type} is not a collection.");
            }

            return genericListType!.GetGenericArguments()[0];
        }

        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            return typeof(object);
        }

        return type;
    }

    private static bool ImplementsGenericDefinition(Type type, Type genericInterfaceDefinition, out Type implementingType)
    {
        if (!genericInterfaceDefinition.IsInterface || !genericInterfaceDefinition.IsGenericTypeDefinition)
        {
            throw new ArgumentNullException($"'{genericInterfaceDefinition}' is not a generic interface definition.");
        }

        if (type.IsInterface)
        {
            if (type.IsGenericType)
            {
                Type interfaceDefinition = type.GetGenericTypeDefinition();

                if (genericInterfaceDefinition == interfaceDefinition)
                {
                    implementingType = type;
                    return true;
                }
            }
        }

        foreach (Type i in type.GetInterfaces())
        {
            if (i.IsGenericType)
            {
                Type interfaceDefinition = i.GetGenericTypeDefinition();

                if (genericInterfaceDefinition == interfaceDefinition)
                {
                    implementingType = i;
                    return true;
                }
            }
        }

        implementingType = null;
        return false;
    }

    public static bool IsAnonymousType(this Type type)
    {
        var typeName = type.Name;

        var isAnonymousType = Attribute.IsDefined(type, typeof(CompilerGeneratedAttribute), false)
                              && type.IsGenericType
                              && type.IsSealed
                              && type.BaseType == typeof(object)
                              && type.Namespace == null
                              && (typeName.Contains("AnonymousType") ||
                                  typeName.Contains("AnonType"))
                              && (typeName.IndexOf("<>", StringComparison.OrdinalIgnoreCase) > -1 ||
                                  typeName.IndexOf("VB$", StringComparison.OrdinalIgnoreCase) > -1);

        return isAnonymousType;
    }

    public static bool ContainsAnonymousType(this Type type)
    {
        var elementType = GetInnerElementType(type);

        while (elementType != null && elementType != typeof(object) && type != typeof(string))
        {
            type = elementType;
            elementType = GetInnerElementType(type);
        }

        return type.IsAnonymousType();
    }

    public static Type GetInnerElementType(Type type)
    {
        var elementType = type.IsArray ? type.GetElementType() : type.GetInterfaces().FirstOrDefault(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GenericTypeArguments.FirstOrDefault() ?? typeof(object);

        return elementType;
    }

    public static bool IsGenericCollection(this Type type)
    {
        var hasICollection = type.GetInterfaces().FirstOrDefault(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(ICollection<>)) != null;

        return hasICollection;
    }

    public static bool CanPopulateCollectionInitializer(this Type type)
    {
        if (!typeof(IEnumerable).IsAssignableFrom(type))
        {
            return false;
        }

        var isDictionary = typeof(IDictionary).IsAssignableFrom(type)
                           || type.GetInterfaces().Concat([type])
                               .Any(candidate => candidate.IsGenericType
                                                 && candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>));

        return HasCollectionInitializerAddMethod(type, isDictionary ? 2 : 1);
    }

    private static bool HasCollectionInitializerAddMethod(Type type, int addParameterCount)
    {
        var types = type.IsInterface ? type.GetInterfaces().Concat([type]) : [type];

        return types.SelectMany(candidate => candidate.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            .Any(method => method.Name == "Add"
                           && method.GetParameters().Length == addParameterCount);
    }

    public static bool IsPublicImmutableOrFrozenCollection(this Type type)
    {
        var typeFullName = type.FullName ?? "";

        return type.IsPublic && typeFullName.StartsWith("System.Collections.Immutable") || IsFrozenCollection(typeFullName);
    }

    private static bool IsFrozenCollection(string typeFullName)
    {
        return typeFullName.StartsWith("System.Collections.Frozen");
    }

    public static string GetImmutableOrFrozenTypeName(this Type type)
    {
        var typeFullName = type.FullName;
        var typeName = type.Name;
        if (IsFrozenCollection(typeFullName))
        {
            typeName = typeName.Substring(typeName.IndexOf("Frozen", StringComparison.Ordinal));
        }
        return typeName.Split('`')[0];
    }

    public static bool IsReadonlyCollection(this Type type)
    {
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ReadOnlyCollection<>);
    }

    public static bool IsTuple(this Type type)
    {
        if (!type.IsGenericType)
            return false;

        var openType = type.GetGenericTypeDefinition();

        return openType == typeof(Tuple<>)
               || openType == typeof(Tuple<,>)
               || openType == typeof(Tuple<,,>)
               || openType == typeof(Tuple<,,,>)
               || openType == typeof(Tuple<,,,,>)
               || openType == typeof(Tuple<,,,,,>)
               || openType == typeof(Tuple<,,,,,,>)
               || (openType == typeof(Tuple<,,,,,,,>) && IsTuple(type.GetGenericArguments()[7]));
    }

    public static bool IsValueTuple(this Type type)
    {
        if (!type.IsGenericType || !type.IsValueType)
            return false;

        var openType = type.GetGenericTypeDefinition();
        var openTypeFullName = openType.FullName ?? "";

        return openTypeFullName.StartsWith("System.ValueTuple`");
    }

    public static bool IsKeyValuePair(this Type type)
    {
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);
    }

    public static object GetDefaultValue(Type type)
    {
        if (!type.IsValueType)
            return null;
        if (type == typeof(bool))
            return false;
        if (type == typeof(char))
            return '\0';
        if (type == typeof(sbyte))
            return (sbyte)0;
        if (type == typeof(byte))
            return (byte)0;
        if (type == typeof(short))
            return (short)0;
        if (type == typeof(ushort))
            return (ushort)0;
        if (type == typeof(int))
            return 0;
        if (type == typeof(uint))
            return 0U;
        if (type == typeof(long))
            return 0L;
        if (type == typeof(ulong))
            return 0UL;
        if (type == typeof(float))
            return 0f;
        if (type == typeof(double))
            return 0.0;
        if (type == typeof(decimal))
            return 0m;
        if (type == typeof(DateTime))
            return new DateTime();
        if (type == typeof(BigInteger))
            return BigInteger.Zero;
        if (type == typeof(Guid))
            return Guid.Empty;
        if (type == typeof(DateTimeOffset))
            return DateTimeOffset.MinValue;
        if (type == typeof(TimeSpan))
            return TimeSpan.Zero;
        if (IsNullableType(type))
            return null;

        try
        {
            // possibly use IL initobj for perf here?
            return Activator.CreateInstance(type);
        }
        catch
        {
            return 0;
        }
    }

    public static object GetDefaultValue(MemberDescription memberDescription)
    {
        return memberDescription.DefaultValueAttributeValue ?? GetDefaultValue(memberDescription.Type);
    }

    public static bool IsNullableType(this Type t)
    {
        return t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Nullable<>);
    }

    public static bool IsGrouping(this Type type)
    {
        return type.GetInterfaces()
            .Concat([type])
            .Any(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IGrouping<,>));
    }

    public static bool IsLookup(this Type type)
    {
        return type.GetInterfaces()
            .Concat([type])
            .Any(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(ILookup<,>));
    }

    public static bool IsPrimitiveOrNull(object @object)
    {
        return @object == null || IsPrimitiveInternal(@object.GetType());
    }

    public static bool IsPrimitive(Type type)
    {
        return IsPrimitiveInternal(type);
    }

    private static bool IsPrimitiveInternal(Type type)
    {
        return type == typeof(string)
               || type == typeof(decimal)
               || type.IsPrimitive
                    && type != typeof(IntPtr)
                    && type != typeof(UIntPtr);
    }

    public static bool IsDateOnly(this Type objectType)
    {
        return objectType.Namespace == "System" && objectType.Name == "DateOnly";
    }

    public static bool IsTimeOnly(this Type objectType)
    {
        return objectType.Namespace == "System" && objectType.Name == "TimeOnly";
    }

    public static bool IsRecord(this Type objectType)
    {
        var constructor = objectType.GetConstructors().FirstOrDefault();

        if (constructor == null)
        {
            return false;
        }

        if (objectType.GetMethods().All(m => m.Name != "<Clone>$"))
        {
            return false;
        }

        var properties = objectType.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic).Where(x => x.CanWrite);

        return constructor
            .GetParameters()
            .Select(x => new { x.Name, Type = x.ParameterType })
            .SequenceEqual(properties.Select(x => new { x.Name, Type = x.PropertyType }));
    }

    public static object GetValue(PropertyInfo propertyInfo, object instance)
        => GetValue(propertyInfo, instance, out _);

    internal static object GetValue(PropertyInfo propertyInfo, object instance, out Exception error)
    {
        try
        {
            error = null;
            return propertyInfo.GetValue(instance);
        }
        catch (Exception exception)
        {
            error = exception;
            return exception.ToString();
        }
    }

    public static object GetValue(FieldInfo fieldInfo, object instance)
    {
        try
        {
            return fieldInfo.GetValue(instance);
        }
        catch (Exception exception)
        {
            return exception.ToString();
        }
    }

    public static bool IsIndexer(PropertyInfo propertyInfo)
    {
        return propertyInfo.GetIndexParameters().Length > 0;
    }
}
