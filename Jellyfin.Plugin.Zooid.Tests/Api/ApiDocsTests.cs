using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Services.Links;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// docs/API.md must name every route the plugin answers, each once, in lowercase, and nothing the plugin does not answer.
/// </summary>
public class ApiDocsTests
{
    private static readonly Regex Heading = new(@"^#{3,4} (.+)$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex Route = new(@"\b(GET|POST|PUT|DELETE) (/[^\s?]+)", RegexOptions.Compiled);

    /// <summary>
    /// Every GET, POST, PUT, and DELETE route has a heading, and every heading names a route.
    /// True: the API page matches what the plugin answers.
    /// False: a route would go undocumented, or the page would describe one that is gone.
    /// </summary>
    [Fact]
    public void ApiPage_NamesEveryRouteAndNoOther()
    {
        var answered = Routes();
        var documented = Documented();

        Assert.True(answered.Count > 80, "Only " + answered.Count + " routes were found, so the reflection no longer reads the controllers.");
        Assert.Empty(answered.Except(documented, StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.Empty(documented.Except(answered, StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Every route path on the docs pages is lowercase.
    /// True: paths read the same everywhere.
    /// False: the pages would mix casings for the same route.
    /// </summary>
    [Fact]
    public void DocsPages_WriteRoutesInLowercase()
    {
        var mixed = Directory.EnumerateFiles(Path.Combine(RepoFolder(), "docs"), "*.md")
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"/[Zz]ooid/[^\s`)|""'<>,]*")
                .Select(m => m.Value)
                .Where(path => path != path.ToLowerInvariant())
                .Select(path => Path.GetFileName(file) + ": " + path))
            .ToList();

        Assert.Empty(mixed);
    }

    private static HashSet<string> Documented()
    {
        var text = File.ReadAllText(Path.Combine(RepoFolder(), "docs", "API.md"));
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match heading in Heading.Matches(text))
        {
            foreach (Match route in Route.Matches(heading.Groups[1].Value))
            {
                found.Add(route.Groups[1].Value + " " + Normalize(route.Groups[2].Value));
            }
        }

        return found;
    }

    private static HashSet<string> Routes()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var controller in typeof(ConfigurationController).Assembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var prefix = controller.GetCustomAttribute<RouteAttribute>()?.Template ?? string.Empty;
            foreach (var method in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                foreach (var verb in method.GetCustomAttributes<HttpMethodAttribute>())
                {
                    foreach (var name in verb.HttpMethods.Where(m => m != "HEAD"))
                    {
                        var path = "/" + (string.IsNullOrEmpty(verb.Template) ? prefix : prefix + "/" + verb.Template);
                        found.Add(name + " " + Normalize(path));
                    }
                }
            }
        }

        return found;
    }

    // Parameter names and optional marks differ between code and page, so each {parameter} reads as {}.
    private static string Normalize(string path) => Regex.Replace(path.ToLowerInvariant(), @"\{[^}]*\}", "{}").TrimEnd('/');

    private static string RepoFolder([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
