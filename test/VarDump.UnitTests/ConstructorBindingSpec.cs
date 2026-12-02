using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.VisualBasic;
using VarDump.Visitor;
using VarDump.Visitor.Descriptors;
using VarDump.Visitor.Descriptors.Specific;
using Xunit;

namespace VarDump.UnitTests;

public class ConstructorBindingSpec
{
    [Fact]
    public void BindingIsOptIn()
    {
        var value = new ImmutableMoney("EUR", 12);
        Assert.Contains("new ImmutableMoney()", new CSharpDumper().Dump(value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BindsInParameterOrderAndKeepsRemainingInitializerMembers(bool useNamedArguments)
    {
        var original = new ImmutableMoney("EUR", 12) { Label = "fee" };
        var options = CreateOptions();
        options.UseNamedArgumentsInConstructors = useNamedArguments;

        var expectedCall = useNamedArguments ? "currency: \"EUR\", amount: 12" : "\"EUR\", 12";
        Assert.Contains(expectedCall, new CSharpDumper(options).Dump(original));
        AssertRoundTrips(original, x => (x.Amount, x.Currency, x.Label), options);
    }

    [Fact]
    public void KeepsNullAndDefaultConstructorArguments()
    {
        AssertRoundTrips(new ImmutableMoney(null, 0), x => (x.Currency, x.Amount));
    }

    [Fact]
    public void UsesThePublicConstructorWhenTheParameterlessConstructorIsPrivate()
    {
        AssertRoundTrips(new Entity(42), x => x.Id);
    }

    [Fact]
    public void PassesTheCurrentValueOfAnOptionalParameter()
    {
        AssertRoundTrips(new OptionalEntity(42), x => x.Id);
    }

    [Fact]
    public void BindsPositionalRecordWithAdditionalInitProperty()
    {
        AssertRoundTrips(new MarkedMoney(12) { Currency = "EUR" }, x => x);
    }

    [Fact]
    public void BindsAValueTypeInsteadOfUsingItsImplicitParameterlessConstructor()
    {
        AssertRoundTrips(new GuardedId(42), x => x.Value);
    }

    [Fact]
    public void KeepsThePublicParameterlessConstructorForOrdinaryInitializers()
    {
        AssertRoundTrips(new MutableEntity { Id = 42 }, x => x.Id);
    }

    [Fact]
    public void UsesThePropertyValueAfterMiddlewareReplacement()
    {
        var options = CreateOptions();
        options.Descriptors.Add(new ObjectContentReplacer
        {
            Replacement = description => description.Name == nameof(ImmutableMoney.Currency)
                ? description with { Value = "MASKED" }
                : description
        });
        Assert.Equal("MASKED", Recreate(new ImmutableMoney("EUR", 12), options, visualBasic: false).Currency);
        Assert.Equal("MASKED", Recreate(new ImmutableMoney("EUR", 12), options, visualBasic: true).Currency);
    }

    [Fact]
    public void ReportsWhenMiddlewareRemovesAnArgumentSource()
    {
        var options = CreateOptions();
        options.Descriptors.Add(new ObjectMembersFilter
        {
            Condition = property => property.Name != nameof(ImmutableMoney.Currency)
        });
        AssertDiagnostic(new ImmutableMoney("EUR", 12), "parameter 'currency'", options);
    }

    [Fact]
    public void PreservesExplicitConstructorArguments()
    {
        var options = CreateOptions();
        options.Descriptors.Add(new ManualBinding());
        AssertRoundTrips(new UnmappedEntity(42), x => x.Id, options);
    }

    [Fact]
    public void FallsBackWithoutEmittingArgumentOnlyProperties()
    {
        var options = CreateOptions();
        options.ConstructorBinding = ConstructorBindingMode.WhenPossible;
        var result = new CSharpDumper(options).Dump(new PartiallyMappedEntity(42, "missing"));
        Assert.Equal("new ConstructorBindingSpec.PartiallyMappedEntity()", result);
    }

    [Fact]
    public void ReportsMissingArgumentsAndUnsupportedOverloads()
    {
        AssertDiagnostic(new UnmappedEntity(42), "parameter 'key'");
        AssertDiagnostic(new OverloadedEntity(42), "multiple public constructors");
        AssertDiagnostic(FactoryEntity.Create(), "no public instance constructor");
    }

    [Fact]
    public void ReportsAnUnreadableConstructorValue()
    {
        var value = new ThrowingGetter("secret");
        var options = CreateOptions();
        AssertDiagnostic(value, "property 'Value' did not provide a usable value", options);
        Assert.DoesNotContain("secret", new CSharpDumper(options).Dump(value));
        Assert.DoesNotContain("secret", new VisualBasicDumper(options).Dump(value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiagnosticUsesATypedDefaultAndKeepsLaterArguments(bool visualBasic)
    {
        var options = CreateOptions();
        var value = new Envelope(new UnmappedEntity(42), 7);
        var restored = Recreate(value, options, visualBasic);
        Assert.Null(restored.Entity);
        Assert.Equal(7, restored.Sequence);

        var structValue = Recreate(new UnmappedId(42), options, visualBasic);
        Assert.Equal(0, structValue.Value);
    }

    [Fact]
    public void StreamsTheDiagnosticIntoTheDump()
    {
        var options = CreateOptions();
        options.GenerateVariableInitializer = true;
        var value = new UnmappedEntity(42);
        var dumpers = new IDumper[] { new CSharpDumper(options), new VisualBasicDumper(options) };

        foreach (var dumper in dumpers)
        {
            using var writer = new StringWriter();
            dumper.Dump(value, writer);
            var output = writer.ToString();
            Assert.Contains("parameter 'key'", output);
            Assert.Equal(dumper.Dump(value), output);
        }
    }

#if NET10_0_OR_GREATER
    [Fact]
    public void ReportsWhenABoundPropertyStillRequiresAnInitializer()
    {
        var value = new RequiredEntity(42) { Id = 42 };
        AssertDiagnostic(value, "property 'Id' must also be assigned");
    }
#endif

    private static DumpOptions CreateOptions() => new()
    {
        ConstructorBinding = ConstructorBindingMode.WithDiagnostics,
        GenerateVariableInitializer = false,
        TypeNamePolicy = TypeNamingPolicy.NestedQualified
    };

    private static void AssertDiagnostic(object value, string reason, DumpOptions options = null)
    {
        options ??= CreateOptions();
        const string diagnostic = "Cannot bind a constructor";
        var outputs = new[]
        {
            new CSharpDumper(options).Dump(value),
            new VisualBasicDumper(options).Dump(value)
        };
        Assert.Contains("// " + diagnostic, outputs[0]);
        Assert.Contains("'" + diagnostic, outputs[1]);
        foreach (var output in outputs)
        {
            Assert.Contains(value.GetType().Name, output);
            Assert.Contains(reason, output);
        }
    }

    private static void AssertRoundTrips<T, TState>(T value, Func<T, TState> state, DumpOptions options = null)
    {
        options ??= CreateOptions();
        Assert.Equal(state(value), state(Recreate(value, options, visualBasic: false)));
        Assert.Equal(state(value), state(Recreate(value, options, visualBasic: true)));
    }

    private static T Recreate<T>(T value, DumpOptions options, bool visualBasic)
    {
        var expression = visualBasic ? new VisualBasicDumper(options).Dump(value) : new CSharpDumper(options).Dump(value);
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
            .Select(assembly => assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => MetadataReference.CreateFromFile(path));
        var name = "ConstructorBinding_" + Guid.NewGuid().ToString("N");

        Compilation compilation;
        if (visualBasic)
        {
            var syntax = VisualBasicSyntaxTree.ParseText($"""
                Imports VarDump.UnitTests
                Public Class Generated
                    Public Shared Function Create() As Object
                        Return {expression}
                    End Function
                End Class
                """);
            compilation = VisualBasicCompilation.Create(name, [syntax], references,
                new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optionStrict: OptionStrict.On));
        }
        else
        {
            var syntax = CSharpSyntaxTree.ParseText($$"""
                using VarDump.UnitTests;
                public static class Generated
                {
                    public static object Create() => {{expression}};
                }
                """);
            compilation = CSharpCompilation.Create(name, [syntax], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        }

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, expression + Environment.NewLine + string.Join(Environment.NewLine, result.Diagnostics));

        var generated = Assembly.Load(stream.ToArray()).GetType("Generated");
        return (T)generated.GetMethod("Create").Invoke(null, null);
    }

    public sealed class ImmutableMoney(string currency, int amount)
    {
        public int Amount { get; } = amount;
        public string Currency { get; } = currency;
        public string Label { get; set; }
    }

    public sealed class Entity
    {
        private Entity() { }
        public Entity(int id) => Id = id;
        public int Id { get; private set; }
    }

    public sealed class OptionalEntity(int id = 0)
    {
        public int Id { get; private set; } = id;
    }

    public sealed record MarkedMoney(int Amount)
    {
        public string Currency { get; init; } = "";
    }

    public readonly record struct GuardedId
    {
        public GuardedId(int value)
        {
            if (value <= 0)
                throw new ArgumentOutOfRangeException(nameof(value));

            Value = value;
        }

        public int Value { get; }
    }

    public sealed class MutableEntity
    {
        public MutableEntity() { }
        public MutableEntity(int id) => Id = id;
        public int Id { get; set; }
    }

    public sealed class UnmappedEntity(int key)
    {
        public int Id { get; } = key;
    }

    public sealed class Envelope(UnmappedEntity entity, int sequence)
    {
        public UnmappedEntity Entity { get; } = entity;
        public int Sequence { get; } = sequence;
    }

    public readonly struct UnmappedId(int key)
    {
        public int Value { get; } = key;
    }

    public sealed class PartiallyMappedEntity(int id, string title)
    {
        public int Id { get; } = id;
        public int TitleLength { get; } = title.Length;
    }

    public sealed class OverloadedEntity(int id)
    {
        public OverloadedEntity(int id, string label) : this(id) => Label = label;
        public int Id { get; } = id;
        public string Label { get; }
    }

    public sealed class FactoryEntity
    {
        private FactoryEntity() { }
        public static FactoryEntity Create() => new();
    }

    public sealed class ThrowingGetter(string value)
    {
        public string Value => throw new InvalidOperationException(value);
    }

#if NET10_0_OR_GREATER
    public sealed class RequiredEntity(int id)
    {
        public required int Id { get; init; } = id;
    }
#endif

    private sealed class ManualBinding : IObjectDescriptorMiddleware
    {
        public IObjectDescription GetObjectDescription(object value, Type type, Func<IObjectDescription> previous)
        {
            var description = previous();
            if (value is UnmappedEntity entity)
            {
                description.ConstructorArguments =
                [
                    new ConstructorArgumentDescription { Name = "key", Type = typeof(int), Value = entity.Id }
                ];
            }

            return description;
        }
    }
}
