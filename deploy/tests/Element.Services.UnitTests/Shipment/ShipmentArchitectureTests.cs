using System.Reflection;
using Element.Services.Shipment.API.Controllers;
using Element.Services.Shipment.Core.Application;
using Element.Services.Shipment.Core.Domain;
using Element.Services.Shipment.Infrastructure.Consumers;
using Element.Services.Shipment.Infrastructure.Data;
using Element.Shared.Events;
using MassTransit;

namespace Element.Services.UnitTests.Shipment;

/// <summary>Dependencies point inwards (ADR 0003): domain, then use cases, then everything that touches the outside.</summary>
public class ShipmentArchitectureTests
{
    [Fact]
    public void Core_ReferencesNothingButTheBaseLibrary()
    {
        var references = typeof(OrderShipment).Assembly.GetReferencedAssemblies().Select(reference => reference.Name!);

        Assert.All(references, name => Assert.StartsWith("System.", name));
    }

    [Fact]
    public void Domain_DoesNotKnowTheUseCases()
    {
        var domain = typeof(OrderShipment).Assembly.GetTypes().Where(type => type.Namespace == typeof(OrderShipment).Namespace).ToList();

        Assert.NotEmpty(domain);
        Assert.DoesNotContain(domain.SelectMany(NamedTypes), type => type.Namespace == typeof(ShipmentService).Namespace);
    }

    [Theory]
    [InlineData(typeof(ShipmentsController))]
    [InlineData(typeof(ShipmentRequestedConsumer))]
    [InlineData(typeof(UserDeletedConsumer))]
    public void ControllersAndConsumers_ReachTheStoreOnlyThroughAPort(Type entryPoint)
    {
        Assert.DoesNotContain(NamedTypes(entryPoint), type => type.Namespace == typeof(ShipmentDbContext).Namespace);
    }

    [Fact]
    public void EveryControllerAndConsumer_IsCheckedAbove()
    {
        var entryPoints = typeof(ShipmentsController).Assembly.GetTypes().Where(type => type.Name.EndsWith("Controller", StringComparison.Ordinal))
            .Concat(typeof(ShipmentDbContext).Assembly.GetTypes().Where(type => type.IsAssignableTo(typeof(IConsumer))));

        Assert.Equal([nameof(ShipmentRequestedConsumer), nameof(ShipmentsController), nameof(UserDeletedConsumer)], entryPoints.Select(type => type.Name).Order());
    }

    /// <summary>The types a class names in its fields, constructors and methods.</summary>
    private static IEnumerable<Type> NamedTypes(Type type)
    {
        const BindingFlags everything = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        return type.GetFields(everything).Select(field => field.FieldType)
            .Concat(type.GetConstructors(everything).SelectMany(constructor => constructor.GetParameters()).Select(parameter => parameter.ParameterType))
            .Concat(type.GetMethods(everything).SelectMany(method => method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType)))
            .SelectMany(used => used.GetGenericArguments().Append(used));
    }
}
