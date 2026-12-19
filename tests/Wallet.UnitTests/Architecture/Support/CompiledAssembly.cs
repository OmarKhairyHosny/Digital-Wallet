using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Wallet.UnitTests.Architecture.Support;

/// <summary>A type another assembly's code uses, as the compiled code names it.</summary>
/// <param name="Assembly">The assembly the type is found in.</param>
/// <param name="FullName">Namespace and name, with <c>+</c> before a nested type's name.</param>
internal sealed record UsedType(string Assembly, string Namespace, string FullName);

/// <summary>A member of an outside type that another assembly's code uses.</summary>
/// <param name="Type">The type that holds the member.</param>
/// <param name="Name">The member's name as compiled; a property getter is <c>get_Name</c>.</param>
internal sealed record UsedMember(UsedType Type, string Name);

/// <summary>
/// A project's compiled assembly, read as metadata without loading it. The metadata
/// names every outside assembly and every outside type the code uses, so it sees a use
/// of one type that a project reference cannot tell apart from the rest of the project.
/// </summary>
internal sealed class CompiledAssembly
{
    private CompiledAssembly(
        IReadOnlyList<string> referencedAssemblies,
        IReadOnlyList<UsedType> usedTypes,
        IReadOnlyList<UsedMember> usedMembers)
    {
        ReferencedAssemblies = referencedAssemblies;
        UsedTypes = usedTypes;
        UsedMembers = usedMembers;
    }

    public IReadOnlyList<string> ReferencedAssemblies { get; }

    public IReadOnlyList<UsedType> UsedTypes { get; }

    /// <summary>The members of outside types the code calls or reads, such as a property getter.</summary>
    public IReadOnlyList<UsedMember> UsedMembers { get; }

    /// <summary>Reads the assembly the test project's references copied next to the tests.</summary>
    public static CompiledAssembly Named(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"{name}.dll is not beside the tests: Wallet.UnitTests must reference src/{name}.");
        }

        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();

        var referencedAssemblies = metadata.AssemblyReferences
            .Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))
            .ToArray();

        var usedTypes = new List<UsedType>();
        foreach (var handle in metadata.TypeReferences)
        {
            if (Describe(metadata, handle) is { } used)
            {
                usedTypes.Add(used);
            }
        }

        var usedMembers = new List<UsedMember>();
        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind == HandleKind.TypeReference
                && Describe(metadata, (TypeReferenceHandle)member.Parent) is { } holder)
            {
                usedMembers.Add(new UsedMember(holder, metadata.GetString(member.Name)));
            }
        }

        return new CompiledAssembly(referencedAssemblies, usedTypes, usedMembers);
    }

    private static UsedType? Describe(MetadataReader metadata, TypeReferenceHandle handle)
    {
        var type = metadata.GetTypeReference(handle);
        var name = metadata.GetString(type.Name);
        var scope = type.ResolutionScope;

        // A nested type is scoped by the type that holds it: walk out to the outermost one.
        while (scope.Kind == HandleKind.TypeReference)
        {
            var outer = metadata.GetTypeReference((TypeReferenceHandle)scope);
            name = metadata.GetString(outer.Name) + "+" + name;
            type = outer;
            scope = outer.ResolutionScope;
        }

        if (scope.Kind != HandleKind.AssemblyReference)
        {
            return null;
        }

        var assembly = metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
        var @namespace = metadata.GetString(type.Namespace);
        var fullName = @namespace.Length == 0 ? name : @namespace + "." + name;
        return new UsedType(assembly, @namespace, fullName);
    }
}
