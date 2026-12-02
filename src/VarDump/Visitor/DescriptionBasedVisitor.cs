using System;
using VarDump.CodeDom.Compiler;
using VarDump.Extensions;
using VarDump.Visitor.Descriptors;
using VarDump.Visitor.Descriptors.Implementation;

namespace VarDump.Visitor;

internal sealed class DescriptionBasedVisitor : ISpecificVisitor
{
    private readonly ICodeWriter _codeWriter;
    private readonly IObjectDescriptor _objectDescriptor;
    private readonly DumpOptions _options;
    private readonly ObjectDescriptionWriter _descriptionWriter;
    private readonly ObjectConstructorBinder _constructorBinder;

    public DescriptionBasedVisitor(ICodeWriter codeWriter,
        INextDepthVisitor nextDepthVisitor,
        DumpOptions options)
    {
        _codeWriter = codeWriter;
        _options = options;
        if (options.ConstructorBinding != ConstructorBindingMode.Disabled)
        {
            _constructorBinder = new ObjectConstructorBinder();
        }

        _objectDescriptor = new CachingObjectPropertiesDescriptor(
            new ObjectPropertiesDescriptor(
                options.GetPropertiesBindingFlags,
                options.IgnoreReadonlyProperties,
                includeReadonlyCollectionInitializers: codeWriter.SupportsReadonlyCollectionInitializers
                                                       && options.CollectionLiteralStyle == CollectionLiteralStyle.Initializer,
                constructorBinder: _constructorBinder));

        if (options.GetFieldsBindingFlags != null)
        {
            _objectDescriptor = _objectDescriptor.Concat(new ObjectFieldsDescriptor(options.GetFieldsBindingFlags.Value, options.GetBaseClassFields));
        }

        if (options.Descriptors?.Count > 0)
        {
            _objectDescriptor = _objectDescriptor.ApplyMiddleware(options.Descriptors);
        }

        _descriptionWriter = new ObjectDescriptionWriter(nextDepthVisitor, codeWriter);
    }

    public void Visit(object o, Type objectType, VisitContext context)
    {
        if (!context.TryAddVisited(o))
        {
            _codeWriter.WriteCircularReferenceDetected();
            return;
        }

        try
        {
            var objectDescription = _objectDescriptor.GetObjectDescription(o, objectType);
            objectDescription.Type ??= objectType;
            var bindingFailure = _constructorBinder?.Bind(objectDescription, objectType);
            if (bindingFailure != null && _options.ConstructorBinding == ConstructorBindingMode.WithDiagnostics)
            {
                var type = objectDescription.Type;
                _codeWriter.WriteCast(type, () =>
                {
                    // Terminate the comment before writing the value so later arguments and members can still be emitted.
                    _codeWriter.WriteComment($"Cannot bind a constructor for '{objectType}': {bindingFailure}", noNewLine: false);
                    _codeWriter.WriteDefaultValue(type);
                });
                return;
            }

            _descriptionWriter.Write(objectDescription, context, _options);
        }
        finally
        {
            context.RemoveVisited(o);
        }
    }
}
