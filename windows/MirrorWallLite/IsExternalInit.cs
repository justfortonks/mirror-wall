// Required by the C# compiler for init-only properties on records targeting .NET Framework.
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit { }

// C# 11 required members on the shared Cast handshake.
internal sealed class RequiredMemberAttribute : Attribute { }
internal sealed class CompilerFeatureRequiredAttribute(string featureName) : Attribute
{
    public string FeatureName { get; } = featureName;
}
