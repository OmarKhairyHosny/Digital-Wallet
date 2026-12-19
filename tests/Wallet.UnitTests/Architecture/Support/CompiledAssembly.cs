using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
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

/// <summary>One of the code's own methods calling a member of an outside type.</summary>
/// <param name="Member">The outside member called.</param>
/// <param name="Caller">The calling method, as <c>Namespace.Type.Method</c>, with <c>+</c> before a nested type's name.</param>
internal sealed record MemberCall(UsedMember Member, string Caller);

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
        IReadOnlyList<UsedMember> usedMembers,
        IReadOnlyList<MemberCall> calls)
    {
        ReferencedAssemblies = referencedAssemblies;
        UsedTypes = usedTypes;
        UsedMembers = usedMembers;
        Calls = calls;
    }

    public IReadOnlyList<string> ReferencedAssemblies { get; }

    public IReadOnlyList<UsedType> UsedTypes { get; }

    /// <summary>The members of outside types the code calls or reads, such as a property getter.</summary>
    public IReadOnlyList<UsedMember> UsedMembers { get; }

    /// <summary>
    /// Every place the code's own methods call a member of an outside type, read from the
    /// compiled method bodies, so a rule can allow a call in one method and nowhere else.
    /// </summary>
    public IReadOnlyList<MemberCall> Calls { get; }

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

        var calls = new List<MemberCall>();
        foreach (var typeHandle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(typeHandle);
            var typeName = NameOf(metadata, type);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                {
                    continue; // Abstract or extern: no body to read.
                }

                var caller = typeName + "." + metadata.GetString(method.Name);
                var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                foreach (var token in MethodTokens(il))
                {
                    if (Called(metadata, MetadataTokens.EntityHandle(token)) is { } member)
                    {
                        calls.Add(new MemberCall(member, caller));
                    }
                }
            }
        }

        return new CompiledAssembly(referencedAssemblies, usedTypes, usedMembers, calls);
    }

    // Each IL instruction's operand type, by opcode value: two-byte opcodes start with 0xFE.
    private static readonly Dictionary<ushort, OperandType> Operands = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => unchecked((ushort)opCode.Value), opCode => opCode.OperandType);

    /// <summary>The method and token operands in a method body, such as the target of each call.</summary>
    private static List<int> MethodTokens(BlobReader il)
    {
        var tokens = new List<int>();
        while (il.RemainingBytes > 0)
        {
            ushort value = il.ReadByte();
            if (value == 0xFE)
            {
                value = (ushort)(0xFE00 | il.ReadByte());
            }

            switch (Operands[value])
            {
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                    tokens.Add(il.ReadInt32());
                    break;
                case OperandType.InlineSwitch:
                    // Read the count first: in "il.Offset += 4 * il.ReadInt32()" the offset
                    // is taken before the read moves past the count, so it lands 4 bytes short.
                    var count = il.ReadInt32();
                    il.Offset += 4 * count;
                    break;
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    il.Offset += 1;
                    break;
                case OperandType.InlineVar:
                    il.Offset += 2;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    il.Offset += 8;
                    break;
                default:
                    il.Offset += 4;
                    break;
            }
        }

        return tokens;
    }

    /// <summary>The outside member a token names, or null when it names the code's own or no member.</summary>
    private static UsedMember? Called(MetadataReader metadata, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.MethodSpecification:
                // A generic method with its type arguments: look at the method itself.
                return Called(metadata, metadata.GetMethodSpecification((MethodSpecificationHandle)handle).Method);
            case HandleKind.MemberReference:
                var member = metadata.GetMemberReference((MemberReferenceHandle)handle);
                return member.Parent.Kind == HandleKind.TypeReference
                    && Describe(metadata, (TypeReferenceHandle)member.Parent) is { } holder
                        ? new UsedMember(holder, metadata.GetString(member.Name))
                        : null;
            default:
                return null;
        }
    }

    private static string NameOf(MetadataReader metadata, TypeDefinition type)
    {
        var name = metadata.GetString(type.Name);
        var outer = type.GetDeclaringType();
        if (!outer.IsNil)
        {
            return NameOf(metadata, metadata.GetTypeDefinition(outer)) + "+" + name;
        }

        var @namespace = metadata.GetString(type.Namespace);
        return @namespace.Length == 0 ? name : @namespace + "." + name;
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
