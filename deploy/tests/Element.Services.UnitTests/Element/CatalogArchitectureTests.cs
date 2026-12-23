using System.Reflection;
using Element.Services.Element.Core.Entities;
using Element.Services.Element.Infrastructure.Persistence;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.UnitTests.Element;

/// <summary>
/// The direction of the dependencies in catalog-service: the core knows no framework, and whoever receives a request
/// or a message reaches the database only through a use case or a query.
/// </summary>
public class CatalogArchitectureTests
{
    private const BindingFlags AllMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Assembly Core = typeof(ChemicalElement).Assembly;
    private static readonly Assembly Infrastructure = typeof(ElementDbContext).Assembly;
    private static readonly Assembly Api = typeof(Services.Element.API.Controllers.ElementsController).Assembly;

    [Fact]
    public void TheCore_DependsOnTheBaseClassLibraryOnly()
    {
        Core.GetReferencedAssemblies().Select(reference => reference.Name)
            .Should().OnlyContain(name => name!.StartsWith("System.") || name == "System" || name == "netstandard");
    }

    [Fact]
    public void TheDomain_DoesNotKnowTheUseCases()
    {
        var domain = Core.GetTypes().Where(type => InNamespace(type, "Domain") || InNamespace(type, "Entities"));

        domain.SelectMany(TypesUsedBy).Should().NotContain(type => InNamespace(type, "Application"));
    }

    [Fact]
    public void ControllersAndConsumers_DoNotTouchTheDatabase()
    {
        var entrances = Api.GetTypes().Concat(Infrastructure.GetTypes())
            .Where(type => typeof(ControllerBase).IsAssignableFrom(type) || typeof(IConsumer).IsAssignableFrom(type))
            .ToList();

        entrances.Should().HaveCountGreaterThan(8, "the controllers and the four consumers were found");
        entrances.SelectMany(TypesUsedBy).Should().NotContain(type =>
            typeof(DbContext).IsAssignableFrom(type) || type.Namespace!.EndsWith(".Persistence") || type.Namespace!.StartsWith("Microsoft.EntityFrameworkCore"));
    }

    [Fact]
    public void PriceAndStock_HaveNoSetterThatBypassesARule()
    {
        var settable = Core.GetTypes()
            .Where(type => InNamespace(type, "Entities") && type.IsClass)
            .SelectMany(type => type.GetProperties())
            .Where(property => property.SetMethod is { IsPublic: true } setter && !IsInitOnly(setter))
            .Select(property => $"{property.DeclaringType!.Name}.{property.Name}");

        settable.Should().BeEmpty();
    }

    private static bool IsInitOnly(MethodInfo setter) =>
        setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit));

    private static bool InNamespace(Type type, string part) => type.Namespace?.StartsWith($"Element.Services.Element.Core.{part}") == true;

    /// <summary>The types in the signatures and fields of a type, and in the local variables of its methods (async ones included).</summary>
    private static IEnumerable<Type> TypesUsedBy(Type type)
    {
        var self = type.GetNestedTypes(AllMembers).Append(type).ToList();
        return self.SelectMany(part => part.GetFields(AllMembers).Select(field => field.FieldType)
                .Concat(part.GetConstructors(AllMembers).SelectMany(Signature))
                .Concat(part.GetMethods(AllMembers).SelectMany(method => Signature(method).Append(method.ReturnType))))
            .SelectMany(Flatten)
            .Where(used => used.Namespace is not null)
            .Distinct();
    }

    private static IEnumerable<Type> Signature(MethodBase method) =>
        method.GetParameters().Select(parameter => parameter.ParameterType)
            .Concat(method.GetMethodBody()?.LocalVariables.Select(local => local.LocalType) ?? []);

    private static IEnumerable<Type> Flatten(Type type) =>
        type.IsGenericType ? type.GetGenericArguments().SelectMany(Flatten).Append(type) : [type.HasElementType ? type.GetElementType()! : type];
}
