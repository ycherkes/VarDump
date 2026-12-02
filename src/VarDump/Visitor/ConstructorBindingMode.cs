namespace VarDump.Visitor;

/// <summary>Controls how VarDump infers constructor arguments for ordinary objects.</summary>
public enum ConstructorBindingMode
{
    /// <summary>Use the default source generation behavior.</summary>
    Disabled,

    /// <summary>Bind an unambiguous public constructor, falling back to an object initializer when binding fails.</summary>
    WhenPossible,

    /// <summary>Write a diagnostic comment and a default value when constructor arguments cannot be inferred.</summary>
    WithDiagnostics
}
