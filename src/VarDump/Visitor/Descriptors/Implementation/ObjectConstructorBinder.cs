using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using VarDump.CodeDom.Common;

namespace VarDump.Visitor.Descriptors.Implementation;

internal sealed class ObjectConstructorBinder(ConstructorBindingMode mode)
{
    private readonly Dictionary<Type, BindingPlan> _plans = [];

    public bool IsCandidate(Type type, PropertyInfo property)
    {
        return IsPublicInstanceProperty(property) &&
               GetPlan(type).Parameters.Any(parameter => Matches(parameter, property.Name, property.PropertyType));
    }

    public void Bind(IObjectDescription description, Type type)
    {
        var plan = GetPlan(type);
        var explicitArguments = description.ConstructorArguments.ToArray();
        description.ConstructorArguments = explicitArguments;

        var properties = description.Properties;
        description.Properties = properties.Where(property => !property.IsConstructorArgumentOnly);

        if (explicitArguments.Length > 0 || !IsSameType(description.Type, plan.Type))
            return;

        if (plan.Failure != null)
        {
            ReportFailure(type, plan.Failure);
            return;
        }

        if (plan.Parameters.Length == 0)
            return;

        // Materialize once so middleware filters and replacements also apply to argument values.
        var describedProperties = properties.ToArray();
        description.Properties = describedProperties.Where(property => !property.IsConstructorArgumentOnly);
        var boundProperties = new PropertyDescription[plan.Parameters.Length];

        for (var index = 0; index < plan.Parameters.Length; index++)
        {
            var parameter = plan.Parameters[index];
            var matches = describedProperties.Where(property => IsPublicInstanceProperty(property.PropertyInfo) &&
                Matches(parameter, property.Name, property.Type)).Take(2).ToArray();
            if (matches.Length != 1)
            {
                ReportFailure(type, $"parameter '{parameter.Name}' ({parameter.ParameterType}) needs exactly one matching public readable instance property.");
                return;
            }

            var property = matches[0];
            if (!plan.SetsRequiredMembers && HasAttribute(property.PropertyInfo, "System.Runtime.CompilerServices.RequiredMemberAttribute"))
            {
                ReportFailure(type, $"property '{property.Name}' must also be assigned in an initializer because the constructor does not set required members.");
                return;
            }

            boundProperties[index] = property;
        }

        var arguments = new ConstructorArgumentDescription[plan.Parameters.Length];
        for (var index = 0; index < plan.Parameters.Length; index++)
        {
            var parameter = plan.Parameters[index];
            var property = boundProperties[index];
            var value = property.Value;
            if (property.ValueReadFailed || !IsArgumentValue(parameter.ParameterType, value))
            {
                ReportFailure(type, $"property '{property.Name}' did not provide a usable value for parameter '{parameter.Name}'.");
                return;
            }

            arguments[index] = new ConstructorArgumentDescription
            {
                Name = parameter.Name,
                Type = parameter.ParameterType,
                Value = value
            };
        }

        description.ConstructorArguments = arguments;
        description.Properties = description.Properties.Where(property => !boundProperties.Any(bound => ReferenceEquals(bound, property)));
    }

    private BindingPlan GetPlan(Type type)
    {
        if (_plans.TryGetValue(type, out var plan))
            return plan;

        CodeTypeInfo typeInfo = type;
        if (type.GetConstructor(Type.EmptyTypes) != null)
        {
            plan = new BindingPlan(typeInfo, []);
        }
        else
        {
            var constructors = type.GetConstructors();
            plan = constructors.Length switch
            {
                0 when type.IsValueType => new BindingPlan(typeInfo, []),
                0 => new BindingPlan(typeInfo, [], failure: "the type has no public instance constructor."),
                1 => new BindingPlan(typeInfo, constructors[0].GetParameters(),
                    HasAttribute(constructors[0], "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute")),
                _ => new BindingPlan(typeInfo, [], failure: "the type has multiple public constructors and none is parameterless.")
            };
        }

        _plans.Add(type, plan);
        return plan;
    }

    private void ReportFailure(Type type, string reason)
    {
        if (mode == ConstructorBindingMode.Strict)
        {
            throw new InvalidOperationException(
                $"Cannot bind a constructor for '{type}': {reason} Configure a descriptor or a known object visitor for this type.");
        }
    }

    private static bool IsPublicInstanceProperty(PropertyInfo property)
        => property.GetGetMethod() is { IsStatic: false } && property.GetIndexParameters().Length == 0;

    private static bool Matches(ParameterInfo parameter, string name, Type type)
        => parameter.ParameterType == type && string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase);

    private static bool IsArgumentValue(Type type, object value)
    {
        var nullableType = Nullable.GetUnderlyingType(type);
        return value == null
            ? !type.IsValueType || nullableType != null
            : (nullableType ?? type).IsInstanceOfType(value);
    }

    private static bool IsSameType(CodeTypeInfo left, CodeTypeInfo right)
    {
        return left.BaseType == right.BaseType &&
               left.ArrayRank == right.ArrayRank &&
               (left.ArrayRank == 0
                   ? left.TypeArguments.Count == right.TypeArguments.Count &&
                     left.TypeArguments.Zip(right.TypeArguments, IsSameType).All(match => match)
                   : IsSameType(left.ArrayElementType, right.ArrayElementType));
    }

    private static bool HasAttribute(MemberInfo member, string fullName)
        => member.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == fullName);

    private sealed class BindingPlan(CodeTypeInfo type, ParameterInfo[] parameters, bool setsRequiredMembers = false,
        string failure = null)
    {
        public CodeTypeInfo Type { get; } = type;
        public ParameterInfo[] Parameters { get; } = parameters;
        public bool SetsRequiredMembers { get; } = setsRequiredMembers;
        public string Failure { get; } = failure;
    }
}
