using System.Reflection;
using System.Runtime.CompilerServices;
using Lumina.Controllers;
using Xunit;

namespace Lumina.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void ControllersAndServices_ShouldNotDependOnConcreteViews()
    {
        Assembly assembly = typeof(WindowChromeController).Assembly;
        var violations = new List<string>();

        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var type in assembly.GetTypes())
        {
            if (type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
                continue;

            string? ns = type.Namespace;
            if (ns is null || (!ns.StartsWith("Lumina.Controllers", StringComparison.Ordinal) &&
                               !ns.StartsWith("Lumina.Services", StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (var field in type.GetFields(Flags))
                CheckType(field.FieldType, $"{type.Name}.{field.Name}", violations);

            foreach (var prop in type.GetProperties(Flags))
                CheckType(prop.PropertyType, $"{type.Name}.{prop.Name}", violations);

            foreach (var ctor in type.GetConstructors(Flags))
            {
                foreach (var param in ctor.GetParameters())
                    CheckType(param.ParameterType, $"{type.Name}({param.Name})", violations);
            }

            foreach (var method in type.GetMethods(Flags))
            {
                if (method.IsSpecialName) continue;
                CheckType(method.ReturnType, $"{type.Name}.{method.Name}() [return]", violations);
                foreach (var param in method.GetParameters())
                    CheckType(param.ParameterType, $"{type.Name}.{method.Name}({param.Name})", violations);
            }
        }

        Assert.Empty(violations);
    }

    private static void CheckType(Type type, string memberLocation, List<string> violations)
    {
        if (IsForbiddenViewType(type))
        {
            violations.Add($"{memberLocation} -> {type.FullName}");
        }

        if (type.IsGenericType)
        {
            foreach (var arg in type.GetGenericArguments())
                CheckType(arg, memberLocation, violations);
        }

        if (type.HasElementType && type.GetElementType() is { } elementType)
        {
            CheckType(elementType, memberLocation, violations);
        }
    }

    private static bool IsForbiddenViewType(Type type)
    {
        string? ns = type.Namespace;
        if (ns is null) return false;
        return ns.Equals("Lumina.Views", StringComparison.Ordinal)
            || ns.StartsWith("Lumina.Views.Controls", StringComparison.Ordinal);
    }
}
