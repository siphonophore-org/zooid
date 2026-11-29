using System.Linq;
using System.Reflection;
using Jellyfin.Plugin.Zooid.Api;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// Only the route that ends the caller's connection may skip the turned off and address lock checks.
/// </summary>
public sealed class ZooidEndsConnectionAttributeTests
{
    /// <summary>
    /// The attribute sits on the signed disconnect route and on no other route.
    /// True: every other signed route keeps refusing a turned off or locked out caller.
    /// False: a turned off connection could read from a route marked by mistake.
    /// </summary>
    [Fact]
    public void Marks_OnlyTheSignedDisconnectRoute()
    {
        var marked = typeof(ZooidEndsConnectionAttribute).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<ZooidEndsConnectionAttribute>() is not null)
            .Select(m => m.DeclaringType!.Name + "." + m.Name)
            .ToArray();

        Assert.Equal(new[] { nameof(ConnectController) + "." + nameof(ConnectController.Disconnect) }, marked);
        Assert.NotNull(typeof(ConnectController).GetMethod(nameof(ConnectController.Disconnect))!.GetCustomAttribute<ZooidSignedAttribute>());
    }
}
