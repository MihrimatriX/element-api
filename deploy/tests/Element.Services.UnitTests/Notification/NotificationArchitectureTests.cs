using System.Reflection;
using Element.Services.Notification.API.Consumers;

namespace Element.Services.UnitTests.Notification;

/// <summary>
/// The layers inside the notification project. It is one project, so the compiler does not keep them apart; this
/// test does, from the types each class mentions in its fields, constructors, properties and methods.
/// </summary>
public class NotificationArchitectureTests
{
    private const string Service = "Element.Services.Notification.API.";
    private static readonly Type[] Types = typeof(UpdateOrderStatusConsumer).Assembly.GetTypes();

    [Theory]
    [InlineData("Domain", "Element.Shared", "MassTransit", "Microsoft.", "System.Net.Http", Service + "Application", Service + "Infrastructure", Service + "Consumers", Service + "Contracts")]
    [InlineData("Application", "Element.Shared", "MassTransit", "Microsoft.AspNetCore", "System.Net.Http", Service + "Infrastructure", Service + "Consumers", Service + "Contracts")]
    [InlineData("Contracts", "MassTransit", "Microsoft.", "System.Net.Http", Service + "Application", Service + "Infrastructure", Service + "Consumers")]
    [InlineData("Consumers", "System.Net.Http", Service + "Infrastructure")]
    [InlineData("Infrastructure", "Element.Shared", "MassTransit", Service + "Consumers", Service + "Contracts")]
    public void ALayer_DoesNotMentionWhatIsNotItsBusiness(string layer, params string[] forbidden)
    {
        var inLayer = Types.Where(type => type.Namespace == Service + layer).ToArray();
        Assert.NotEmpty(inLayer);

        var offences =
            from type in inLayer
            from mentioned in Mentioned(type).Distinct()
            where forbidden.Any(name => (mentioned.Namespace + ".").StartsWith(name.TrimEnd('.') + ".", StringComparison.Ordinal))
            select $"{type.Name} → {mentioned.FullName}";
        Assert.Empty(offences);
    }

    private static IEnumerable<Type> Mentioned(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var mentioned = type.GetInterfaces()
            .Concat(type.GetFields(all).Select(field => field.FieldType))
            .Concat(type.GetProperties(all).Select(property => property.PropertyType))
            .Concat(type.GetConstructors(all).SelectMany(constructor => constructor.GetParameters()).Select(parameter => parameter.ParameterType))
            .Concat(type.GetMethods(all).SelectMany(method => method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType)))
            .Concat(type.GetMethods(all).SelectMany(method => method.GetMethodBody()?.LocalVariables.Select(local => local.LocalType) ?? []));
        return mentioned.SelectMany(Parts);
    }

    /// <summary>The type and everything inside its brackets: Task&lt;List&lt;Uri&gt;&gt; mentions all three.</summary>
    private static IEnumerable<Type> Parts(Type type) =>
        type.HasElementType ? Parts(type.GetElementType()!) : type.GetGenericArguments().SelectMany(Parts).Append(type);
}
