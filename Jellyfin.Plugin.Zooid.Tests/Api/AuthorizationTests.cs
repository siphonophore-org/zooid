using System;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// Every HTTP route the plugin exposes sits behind Jellyfin's RequiresElevation policy, except the link route and the pages' strings.
/// True: a caller without an administrator's token or API key is refused on every route.
/// False: a route is reachable without authentication, which must never ship.
/// </summary>
public class AuthorizationTests
{
    private static readonly Assembly PluginAssembly = typeof(Plugin).Assembly;

    // The one exemption. The URL inside a link is called by Jellyfin's own ffmpeg and static stream
    // proxy, which send no token. It answers loopback callers only, with a per link secret, and is
    // covered by LinkRouteTests.
    private static readonly Type LinkRoute = typeof(Jellyfin.Plugin.Zooid.Api.LinkController);

    // The one anonymous action. It gives the pages their strings, which are not secret.
    private static readonly MethodInfo TranslationsRoute = typeof(Jellyfin.Plugin.Zooid.Api.ConfigurationController).GetMethod(nameof(Jellyfin.Plugin.Zooid.Api.ConfigurationController.Translations))!;

    // The two calls made before two servers share a key. Each is rate limited and checks a code's proof or a signed ticket.
    private static readonly MethodInfo[] UnsignedConnectRoutes =
    {
        typeof(Jellyfin.Plugin.Zooid.Api.ConnectController).GetMethod(nameof(Jellyfin.Plugin.Zooid.Api.ConnectController.Join))!,
        typeof(Jellyfin.Plugin.Zooid.Api.ConnectController).GetMethod(nameof(Jellyfin.Plugin.Zooid.Api.ConnectController.TicketJoin))!,
    };

    private static bool SignedController(Type controller) =>
        controller.GetCustomAttributes<Jellyfin.Plugin.Zooid.Api.ZooidSignedAttribute>(inherit: true).Any();

    private static bool Signed(MethodInfo action) =>
        action.GetCustomAttributes<Jellyfin.Plugin.Zooid.Api.ZooidSignedAttribute>(inherit: true).Any()
        || action.DeclaringType!.GetCustomAttributes<Jellyfin.Plugin.Zooid.Api.ZooidSignedAttribute>(inherit: true).Any();

    // The controllers another server's Zooid calls. Each skips Jellyfin's sign in only for the signature check.
    private static readonly Type[] SignedControllers =
    {
        typeof(Jellyfin.Plugin.Zooid.Api.PeerController),
        typeof(Jellyfin.Plugin.Zooid.Api.ZooidCatalogController),
        typeof(Jellyfin.Plugin.Zooid.Api.ZooidMetadataController),
        typeof(Jellyfin.Plugin.Zooid.Api.ZooidContentController),
        typeof(Jellyfin.Plugin.Zooid.Api.ZooidDepotController),
        typeof(Jellyfin.Plugin.Zooid.Api.ZooidManageController),
    };

    [Fact]
    public void EveryController_RequiresElevation_ExceptThePeerRoutes()
    {
        var peerRoutes = new[] { typeof(Jellyfin.Plugin.Zooid.Api.ConnectController) };
        var controllers = PluginAssembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && !peerRoutes.Contains(t) && t != LinkRoute && !SignedController(t)).ToList();
        Assert.NotEmpty(controllers);
        foreach (var controller in controllers)
        {
            var authorize = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();
            Assert.True(authorize.Count > 0, $"{controller.Name} has no [Authorize] attribute");
            Assert.True(authorize.Any(a => string.Equals(a.Policy, "RequiresElevation", StringComparison.Ordinal)), $"{controller.Name} does not require elevation");
        }
    }

    /// <summary>
    /// The signed controllers are exactly the peer, catalog, metadata, and content routes, each anonymous only alongside the signature check, under Zooid/.
    /// True: every route another server calls needs a request an accepted connection signed.
    /// False: a peer route would be open to any caller, or an operator route would skip sign in.
    /// </summary>
    [Fact]
    public void SignedControllers_AreAnonymousOnlyThroughTheSignatureCheck()
    {
        var signed = PluginAssembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && SignedController(t)).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        Assert.Equal(SignedControllers.OrderBy(t => t.Name, StringComparer.Ordinal), signed);
        foreach (var controller in SignedControllers)
        {
            Assert.NotEmpty(controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
            Assert.Empty(controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true));
            Assert.StartsWith("Zooid/", controller.GetCustomAttribute<RouteAttribute>()!.Template, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A route whose answer is streamed unsigned sits only on a signed controller.
    /// True: the stream exemption only ever skips signing the answer, never checking the request.
    /// False: a route could stream files with no signature check at all.
    /// </summary>
    [Fact]
    public void StreamRoutes_AreOnlyOnSignedControllers()
    {
        var streams = PluginAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<Jellyfin.Plugin.Zooid.Api.ZooidStreamAttribute>().Any())
            .ToList();
        Assert.NotEmpty(streams);
        Assert.All(streams, m => Assert.True(Signed(m), $"{m.DeclaringType!.Name}.{m.Name} streams without a signature check"));
    }

    [Fact]
    public void NoAction_AllowsAnonymous()
    {
        var controllers = PluginAssembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && t != LinkRoute && !SignedController(t));
        foreach (var controller in controllers)
        {
            Assert.False(controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any(), $"{controller.Name} allows anonymous callers");
            foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m != TranslationsRoute && !UnsignedConnectRoutes.Contains(m) && !Signed(m)))
            {
                Assert.False(action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any(), $"{controller.Name}.{action.Name} allows anonymous callers");
            }
        }
    }

    /// <summary>
    /// The link route is the only anonymous route, and it serves nothing but GET and HEAD.
    /// True: the exemption stays exactly one route that reads.
    /// False: the exemption has grown, or the link route accepts writes.
    /// </summary>
    [Fact]
    public void LinkRoute_IsTheOnlyAnonymousRoute_AndOnlyReads()
    {
        var anonymous = PluginAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && t.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any() && !SignedController(t))
            .ToList();
        Assert.Equal(new[] { LinkRoute }, anonymous);

        var verbs = LinkRoute.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>(inherit: true))
            .SelectMany(a => a.HttpMethods)
            .Distinct()
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(new[] { "GET", "HEAD" }, verbs);
    }

    /// <summary>
    /// The Translations action and the two unsigned connect calls are the only anonymous actions that carry no signature check.
    /// True: the strings load before sign in, joins can start, and nothing else opens up.
    /// False: the action lost its exemption, or another action gained one.
    /// </summary>
    [Fact]
    public void TranslationsRoute_IsTheOnlyAnonymousAction_AndOnlyReads()
    {
        var anonymous = PluginAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && t != LinkRoute)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any() && !Signed(m))
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(UnsignedConnectRoutes.Append(TranslationsRoute).OrderBy(m => m.Name, StringComparer.Ordinal), anonymous);

        foreach (var signed in PluginAssembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)).Where(Signed))
        {
            Assert.True(signed.DeclaringType == typeof(Jellyfin.Plugin.Zooid.Api.ConnectController) || signed.DeclaringType!.Name.StartsWith("Zooid", StringComparison.Ordinal) || signed.DeclaringType.Name.StartsWith("Peer", StringComparison.Ordinal), $"{signed.Name} is signed on an operator controller");
        }

        var verbs = TranslationsRoute.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>(inherit: true).SelectMany(a => a.HttpMethods).ToList();
        Assert.Equal(new[] { "GET" }, verbs);
    }
}
