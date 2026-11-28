using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Zooid.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// Every route a page in Web/ calls must be a route a controller answers.
/// </summary>
public class PageRouteTests
{
    // apiRequest('X'...), endpoint: 'X', listEndpoint: 'X', and the other spec endpoints. The quote after the path tells a whole path from a joined one.
    private static readonly Regex Call = new(
        @"(?:apiRequest\(\s*|[A-Za-z]*[eE]ndpoint\s*:\s*)'([A-Za-z0-9/_?=.-]+)'(\s*\+)?(?:[^,)]*,\s*'(GET|POST|PUT|DELETE)')?",
        RegexOptions.Compiled);

    /// <summary>
    /// Each path a page names matches a controller route with the method the page calls it with, and a path built by joining text matches the start of one.
    /// True: no page calls a route that was renamed or removed.
    /// False: a button would answer 404 the first time someone pressed it.
    /// </summary>
    [Fact]
    public void EveryPagePath_HasARoute()
    {
        var routes = Routes();
        var missing = new List<string>();
        var checkedPaths = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(ProjectFolder(), "Web"), "*.js"))
        {
            foreach (Match match in Call.Matches(File.ReadAllText(file)))
            {
                var path = match.Groups[1].Value;
                var joined = match.Groups[2].Success || path.EndsWith('/') || path.EndsWith('?') || path.EndsWith('=');
                path = path.Split('?')[0].TrimEnd('/');
                if (path.Length == 0 || path.StartsWith("Zooid/", StringComparison.Ordinal))
                {
                    path = path.Length == 0 ? path : path["Zooid/".Length..];
                }

                var full = "Zooid/" + path;
                var verb = match.Groups[3].Success ? match.Groups[3].Value : null;
                var found = routes.Any(r => (verb is null || r.Verbs.Contains(verb)) && (joined
                    ? r.Template.StartsWith(full, StringComparison.OrdinalIgnoreCase)
                    : Matches(r.Template, full)));
                checkedPaths += path.Length > 0 ? 1 : 0;
                if (path.Length > 0 && !found)
                {
                    missing.Add(Path.GetFileName(file) + ": " + (verb ?? "any") + " " + match.Groups[1].Value);
                }
            }
        }

        Assert.True(checkedPaths > 50, "Only " + checkedPaths + " page paths were found, so the pattern no longer reads the pages.");
        Assert.Empty(missing);
    }

    // A route template matches when each part is equal or a {parameter}.
    private static bool Matches(string template, string path)
    {
        var a = template.Split('/');
        var b = path.Split('/');
        return a.Length == b.Length && a.Zip(b).All(p => p.First.StartsWith('{') || string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase));
    }

    private static List<(string Template, IReadOnlyCollection<string> Verbs)> Routes()
    {
        var routes = new List<(string Template, IReadOnlyCollection<string> Verbs)>();
        foreach (var controller in typeof(ConfigurationController).Assembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var prefix = controller.GetCustomAttribute<RouteAttribute>()?.Template ?? string.Empty;
            foreach (var method in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                foreach (var verb in method.GetCustomAttributes<HttpMethodAttribute>())
                {
                    routes.Add((string.IsNullOrEmpty(verb.Template) ? prefix : prefix + "/" + verb.Template, verb.HttpMethods.ToList()));
                }
            }
        }

        return routes;
    }

    private static string ProjectFolder([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "Jellyfin.Plugin.Zooid"));
}
