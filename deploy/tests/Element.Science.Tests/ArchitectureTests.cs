using System.Reflection;
using System.Reflection.Emit;

namespace Element.Science.Tests;

/// <summary>
/// The rules of the catalogue and of chemistry must not know that a web server uses them. Checks every type that a member of
/// these namespaces names in its signature or in its code, so passing an HttpRequest into the engine again fails here.
/// </summary>
public class ArchitectureTests
{
    private static readonly string[] DomainNamespaces = ["Element.Science.Catalog", "Element.Science.Chemistry"];

    private const BindingFlags Everything =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    [Fact]
    public void DomainTypesDoNotKnowTheWebFrameworkOrTheEdge()
    {
        var domain = typeof(ScienceData).Assembly.GetTypes().Where(IsDomain).ToArray();
        Assert.NotEmpty(domain);

        var leaks = domain
            .SelectMany(type => UsedTypes(type).SelectMany(Unwrap).Where(IsForbidden).Select(used => $"{type.FullName} uses {used.FullName}"))
            .Distinct();

        Assert.Empty(leaks);
    }

    [Fact]
    public void TheCheckSeesTheEdge()
    {
        // The HTTP edge does use the framework; if this finds nothing, the test above proves nothing.
        Assert.Contains(UsedTypes(typeof(Http.CatalogResponses)).SelectMany(Unwrap), IsForbidden);
    }

    [Fact]
    public void TheCheckSeesATypeThatIsOnlyNamedInAStaticInitializer()
    {
        Assert.Contains(UsedTypes(typeof(NamesATypeInAnInitializer)).SelectMany(Unwrap), IsForbidden);
        Assert.Contains(UsedTypes(typeof(CallsAStaticMember)).SelectMany(Unwrap), IsForbidden);
    }

    private static class NamesATypeInAnInitializer
    {
        public static readonly string Name = typeof(Microsoft.AspNetCore.Http.HttpContext).Name;
    }

    private static class CallsAStaticMember
    {
        public static bool IsGet(string method) => Microsoft.AspNetCore.Http.HttpMethods.IsGet(method);
    }

    private static bool IsDomain(Type type) => DomainNamespaces.Contains(type.Namespace);

    private static bool IsForbidden(Type type) =>
        type.Namespace?.StartsWith("Microsoft.", StringComparison.Ordinal) == true
        || type.Namespace is "Element.Science" or "Element.Science.Http" or "Element.Science.Controllers";

    private static IEnumerable<Type> UsedTypes(Type type)
    {
        var fields = type.GetFields(Everything).Select(field => field.FieldType);
        var methods = type.GetMethods(Everything).Cast<MethodBase>().Concat(type.GetConstructors(Everything)).ToArray();
        return [
            .. type.GetInterfaces(),
            .. type.BaseType is { } parent ? [parent] : Type.EmptyTypes,
            .. fields,
            .. methods.SelectMany(method => method.GetParameters()).Select(parameter => parameter.ParameterType),
            .. methods.OfType<MethodInfo>().Select(method => method.ReturnType),
            .. methods.SelectMany(method => method.GetMethodBody()?.LocalVariables ?? []).Select(local => local.LocalType),
            .. methods.SelectMany(TypesInCode),
        ];
    }

    // What the instructions name: typeof(X), new X(), X.Member. Neither a signature nor a local variable shows those.
    private static IEnumerable<Type> TypesInCode(MethodBase method)
    {
        var code = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        var typeArguments = method.DeclaringType!.GetGenericArguments();
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : [];
        for (var at = 0; at < code.Length;)
        {
            var instruction = code[at] == 0xFE ? Instructions[(short)(0xFE00 | code[at + 1])] : Instructions[code[at]];
            at += instruction.Size;
            if (instruction.OperandType is OperandType.InlineType or OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineTok)
            {
                var member = method.Module.ResolveMember(BitConverter.ToInt32(code, at), typeArguments, methodArguments);
                if ((member as Type ?? member?.DeclaringType) is { } type)
                    yield return type;
            }

            at += instruction.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(code, at),
                _ => 4,
            };
        }
    }

    private static readonly Dictionary<short, OpCode> Instructions = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!).ToDictionary(instruction => instruction.Value);

    // Func<HttpRequest, int[]> names Func, HttpRequest, int[] and int.
    private static IEnumerable<Type> Unwrap(Type type) =>
        type.GetGenericArguments().SelectMany(Unwrap).Prepend(type.HasElementType ? type.GetElementType()! : type);
}
