using System.Reflection;
using Element.Gateway.Callers;
using Element.Gateway.Middleware;
using FluentAssertions;

namespace Element.Gateway.Tests;

/// <summary>
/// The direction of dependencies inside the gateway. The rules in <c>Callers</c> know neither HTTP nor Redis nor
/// configuration, and the middleware reaches Redis and identity-service through them only.
/// </summary>
public class ArchitectureTests
{
    private const BindingFlags All =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    [Fact]
    public void TheCallerRules_DependOnNothingButTheLanguageLibrary()
    {
        var foreign = UsedBy(typeof(CallerCheck).Namespace!)
            .Where(used => used.Namespace != typeof(CallerCheck).Namespace)
            .Where(used => !IsPlainSystem(used.Namespace))
            .Select(used => used.FullName);

        foreign.Should().BeEmpty();
    }

    [Fact]
    public void TheMiddleware_ReachesNoStoreAndNoServiceDirectly()
    {
        var foreign = UsedBy(typeof(ApiKeyValidationMiddleware).Namespace!)
            .Where(used => used.Namespace is { } name && (name.StartsWith("StackExchange") || name.StartsWith("System.Net.Http")))
            .Select(used => used.FullName);

        foreign.Should().BeEmpty();
    }

    private static bool IsPlainSystem(string? name) =>
        name is not null && (name == "System" || name.StartsWith("System.")) && !name.StartsWith("System.Net") && !name.StartsWith("System.Text.Json");

    /// <summary>Every type named in a signature, a field or a local variable of the namespace, compiler-made types (async methods, lambdas) included.</summary>
    private static HashSet<Type> UsedBy(string name)
    {
        var used = new HashSet<Type>();
        var owners = typeof(CallerCheck).Assembly.GetTypes().Where(type => type.Namespace == name).ToList();
        owners.Should().NotBeEmpty();
        foreach (var owner in owners)
        {
            Add(owner.BaseType);
            foreach (var contract in owner.GetInterfaces())
                Add(contract);
            foreach (var field in owner.GetFields(All))
                Add(field.FieldType);
            foreach (var method in owner.GetMethods(All).Cast<MethodBase>().Concat(owner.GetConstructors(All)))
            {
                Add((method as MethodInfo)?.ReturnType);
                foreach (var parameter in method.GetParameters())
                    Add(parameter.ParameterType);
                foreach (var local in method.GetMethodBody()?.LocalVariables ?? [])
                    Add(local.LocalType);
            }
        }

        return used;

        void Add(Type? type)
        {
            if (type is null || type.IsGenericParameter)
                return;
            if (type.HasElementType)
            {
                Add(type.GetElementType());
                return;
            }

            foreach (var argument in type.GetGenericArguments())
                Add(argument);
            used.Add(type.IsGenericType ? type.GetGenericTypeDefinition() : type);
        }
    }
}
